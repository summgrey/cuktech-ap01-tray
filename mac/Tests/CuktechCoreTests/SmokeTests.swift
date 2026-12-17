import XCTest
@testable import CuktechCore

final class SmokeTests: XCTestCase {
    func testBuildInfo() {
        XCTAssertFalse(BuildInfo.version.isEmpty)
        XCTAssertEqual(BuildInfo.channel, "mac")
    }
}

/// 0.2.0 的本地定时规则。全部用例都把日历时区钉成 UTC，
/// 免得在 CI 机器（UTC）和开发机（UTC+8）上跑出两种结果。
final class TimerRuleTests: XCTestCase {
    private let utc: Calendar = {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(identifier: "UTC")!
        c.locale = Locale(identifier: "en_US_POSIX")
        return c
    }()

    private func at(_ y: Int, _ mo: Int, _ d: Int, _ h: Int, _ mi: Int, _ s: Int = 0) -> Date {
        var comps = DateComponents()
        comps.year = y
        comps.month = mo
        comps.day = d
        comps.hour = h
        comps.minute = mi
        comps.second = s
        return utc.date(from: comps)!
    }

    /// 每天规则：今天还没到就今天，过了宽限窗就顺延到明天。
    func testDailyRollsToNextDay() {
        let rule = TimerRule(deviceMac: "AABB", port: 1, kind: .daily, hour: 23, minute: 0,
                             createdAt: at(2026, 1, 1, 8, 0))
        // 当天 22:00：今天 23:00 还没到
        XCTAssertEqual(rule.nextDue(after: at(2026, 1, 1, 22, 0), calendar: utc),
                       at(2026, 1, 1, 23, 0))
        // 23:30：刚过点，还在 2 小时宽限窗里 —— 补执行那一次
        XCTAssertEqual(rule.nextDue(after: at(2026, 1, 1, 23, 30), calendar: utc),
                       at(2026, 1, 1, 23, 0))
        // 第二天 01:30：昨天那次已经错过超过 2 小时，顺延到第二天 23:00
        XCTAssertEqual(rule.nextDue(after: at(2026, 1, 2, 1, 30), calendar: utc),
                       at(2026, 1, 2, 23, 0))
    }

    /// 刚过午夜醒来：昨天 23:00 那次还在 2 小时窗里，要补执行昨天的，不能直接算明天。
    func testDailyMidnightCatchUp() {
        var rule = TimerRule(deviceMac: "AABB", port: nil, kind: .daily, hour: 23, minute: 0,
                             createdAt: at(2026, 1, 1, 8, 0))
        // 00:30 醒来：补昨天 23:00（1.5 小时前），而且真的会响
        XCTAssertEqual(rule.nextDue(after: at(2026, 1, 2, 0, 30), calendar: utc),
                       at(2026, 1, 1, 23, 0))
        XCTAssertTrue(rule.shouldFire(now: at(2026, 1, 2, 0, 30), calendar: utc))
        // 执行过之后（lastFiredAt = 昨天 23:00）同一时刻就不再补，顺延到今晚
        rule.lastFiredAt = at(2026, 1, 1, 23, 0)
        XCTAssertEqual(rule.nextDue(after: at(2026, 1, 2, 0, 30), calendar: utc),
                       at(2026, 1, 2, 23, 0))
        XCTAssertFalse(rule.shouldFire(now: at(2026, 1, 2, 0, 30), calendar: utc))
        // 02:00 醒来：昨天那次已经超出 2 小时窗，只等今晚
        let late = TimerRule(deviceMac: "AABB", port: nil, kind: .daily, hour: 23, minute: 0,
                             createdAt: at(2026, 1, 1, 8, 0))
        XCTAssertEqual(late.nextDue(after: at(2026, 1, 2, 2, 0, 1), calendar: utc),
                       at(2026, 1, 2, 23, 0))
    }

    /// 每天规则同一天只响一次：执行完把 lastFiredAt 记上，之后每分钟一拍都不再响。
    func testDailyFiresOnlyOncePerDay() {
        var rule = TimerRule(deviceMac: "AABB", port: 2, kind: .daily, hour: 23, minute: 0,
                             createdAt: at(2026, 1, 1, 8, 0))
        let due = at(2026, 1, 1, 23, 0)
        XCTAssertTrue(rule.shouldFire(now: due, calendar: utc))
        rule.lastFiredAt = due
        for step in 1...120 {
            let now = due.addingTimeInterval(Double(step) * 60)
            XCTAssertFalse(rule.shouldFire(now: now, calendar: utc),
                           "第 \(step) 分钟又被判成到期了")
        }
        XCTAssertEqual(rule.nextDue(after: at(2026, 1, 1, 23, 30), calendar: utc),
                       at(2026, 1, 2, 23, 0))
    }

    /// 一次性规则：错过 2 小时以内补执行，超过就作废。
    func testOnceLateLimitBoundary() {
        let rule = TimerRule(deviceMac: "", port: nil, kind: .once, hour: 12, minute: 0,
                             createdAt: at(2026, 1, 1, 8, 0))
        XCTAssertEqual(rule.nextDue(after: at(2026, 1, 1, 9, 0), calendar: utc),
                       at(2026, 1, 1, 12, 0))
        // 正好 2 小时：还算，补执行
        XCTAssertEqual(rule.nextDue(after: at(2026, 1, 1, 14, 0), calendar: utc),
                       at(2026, 1, 1, 12, 0))
        XCTAssertTrue(rule.shouldFire(now: at(2026, 1, 1, 14, 0), calendar: utc))
        // 多 1 秒：作废
        XCTAssertNil(rule.nextDue(after: at(2026, 1, 1, 14, 0, 1), calendar: utc))
        XCTAssertFalse(rule.shouldFire(now: at(2026, 1, 1, 14, 0, 1), calendar: utc))
    }

    /// 一次性规则执行过就不再执行；没执行但错过太久算过期。
    func testOnceFiredAndExpired() {
        var rule = TimerRule(deviceMac: "", port: 3, kind: .once, hour: 12, minute: 0,
                             createdAt: at(2026, 1, 1, 8, 0))
        XCTAssertFalse(rule.isExpired(now: at(2026, 1, 1, 13, 0), calendar: utc))
        XCTAssertTrue(rule.isExpired(now: at(2026, 1, 1, 15, 0), calendar: utc))
        rule.lastFiredAt = at(2026, 1, 1, 12, 0)
        XCTAssertNil(rule.nextDue(after: at(2026, 1, 1, 12, 1), calendar: utc))
        XCTAssertTrue(rule.isExpired(now: at(2026, 1, 1, 12, 1), calendar: utc))
        // 每天规则永远不会「过期」
        let daily = TimerRule(deviceMac: "", port: 1, kind: .daily, hour: 12, minute: 0,
                              createdAt: at(2026, 1, 1, 8, 0))
        XCTAssertFalse(daily.isExpired(now: at(2026, 6, 1, 15, 0), calendar: utc))
    }

    /// tick 30 秒一拍，定时器偶尔会早醒，所以到期前 60 秒内也算到期。
    func testEarlyTolerance() {
        let rule = TimerRule(deviceMac: "", port: 1, kind: .daily, hour: 12, minute: 0,
                             createdAt: at(2026, 1, 1, 8, 0))
        let due = at(2026, 1, 1, 12, 0)
        XCTAssertFalse(rule.shouldFire(now: due.addingTimeInterval(-90), calendar: utc))
        XCTAssertTrue(rule.shouldFire(now: due.addingTimeInterval(-30), calendar: utc))
        XCTAssertTrue(rule.shouldFire(now: due, calendar: utc))
        XCTAssertTrue(rule.shouldFire(now: due.addingTimeInterval(29), calendar: utc))
    }

    /// 菜单标题：一次性带「今天/明天」，每天就是「每天 23:00」。
    func testTitle() {
        let once = TimerRule(deviceMac: "", port: 1, kind: .once, hour: 22, minute: 30,
                             createdAt: at(2026, 1, 1, 8, 0))
        XCTAssertEqual(once.title(deviceName: "10 号 Ultra", now: at(2026, 1, 1, 9, 0), calendar: utc),
                       "10 号 Ultra · C1 · 22:30（今天）")
        // 22:30 已经过了、还在宽限窗里，标题也还是「今天」
        XCTAssertEqual(once.title(deviceName: "10 号 Ultra", now: at(2026, 1, 1, 23, 0), calendar: utc),
                       "10 号 Ultra · C1 · 22:30（今天）")
        let daily = TimerRule(deviceMac: "", port: nil, kind: .daily, hour: 23, minute: 0,
                              createdAt: at(2026, 1, 1, 8, 0))
        XCTAssertEqual(daily.title(deviceName: "10 号 Ultra", now: at(2026, 1, 1, 9, 0), calendar: utc),
                       "10 号 Ultra · 全部口 · 每天 23:00")
        XCTAssertEqual(daily.actionText, "关全部口")
        XCTAssertEqual(once.actionText, "只关 C1")
    }

    /// config.json 里少字段、字段类型不对都要能读出来，别把整份配置判成坏文件。
    func testDecodeTolerant() throws {
        let json = "{\"kind\":\"daily\",\"hour\":\"oops\",\"port\":9,\"minute\":5}"
        let rule = try JSONDecoder().decode(TimerRule.self, from: Data(json.utf8))
        XCTAssertEqual(rule.kind, .daily)
        XCTAssertEqual(rule.hour, 22)          // 坏值退回默认 22 点
        XCTAssertEqual(rule.minute, 5)
        XCTAssertNil(rule.port)                // 9 越界，当「全部口」
        XCTAssertTrue(rule.enabled)
        XCTAssertTrue(rule.deviceMac.isEmpty)
        // 存一遍再读回来要一模一样
        let full = TimerRule(deviceMac: "AABB", port: 4, kind: .once, hour: 7, minute: 8,
                             createdAt: at(2026, 1, 1, 1, 0))
        let back = try JSONDecoder().decode(TimerRule.self, from: JSONEncoder().encode(full))
        XCTAssertEqual(back, full)
    }
}
