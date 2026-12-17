import XCTest
@testable import CuktechCore

/// 「重新配对换了设备之后，定时规则要跟着换 MAC」的回归测试（issue #10 审查）。
///
/// 起因：`TimerRule.deviceMac` 决定这条规则会不会执行（见 `matches(deviceMac:)`），
/// 但重新配对后只有 `settings.mac` 变了，规则的 `deviceMac` 还是旧值，
/// 结果是「换了充电器之后定时关闭一条都不响」。
final class TimerRuleRebindTests: XCTestCase {

    private let oldMac = "02:11:22:33:44:55"
    private let newMac = "02:11:22:33:44:8A"

    private func rule(_ mac: String, hour: Int = 22, minute: Int = 30, port: Int? = 1) -> TimerRule {
        TimerRule(deviceMac: mac, port: port, kind: .daily, hour: hour, minute: minute)
    }

    /// 绑旧 MAC 的规则全部迁到新 MAC，其它字段一个都不动。
    func testMigratesRulesBoundToOldMac() {
        let rules = [rule(oldMac), rule(oldMac, hour: 23, minute: 0, port: nil)]
        let result = TimerRule.rebind(rules, to: newMac)
        XCTAssertEqual(result.migrated, 2)
        XCTAssertEqual(result.rules.map { $0.deviceMac }, [newMac, newMac])
        XCTAssertEqual(result.rules.map { $0.hour }, [22, 23])
        XCTAssertEqual(result.rules.map { $0.minute }, [30, 0])
        XCTAssertEqual(result.rules.map { $0.port ?? 0 }, [1, 0])
        XCTAssertEqual(result.rules.map { $0.id }, rules.map { $0.id })
    }

    /// 本来就不绑设备的规则（deviceMac 为空串）不算迁移，也不动它。
    func testLeavesUnboundRulesAlone() {
        let result = TimerRule.rebind([rule("")], to: newMac)
        XCTAssertEqual(result.migrated, 0)
        XCTAssertEqual(result.rules[0].deviceMac, "")
    }

    /// 已经指向新 MAC 的规则不重复计数（大小写不同也算同一台）。
    func testSameMacIsNotMigrated() {
        let result = TimerRule.rebind([rule("02:11:22:33:44:8a")], to: newMac)
        XCTAssertEqual(result.migrated, 0)
        XCTAssertEqual(result.rules[0].deviceMac, "02:11:22:33:44:8a")
    }

    /// 新 MAC 是空串（配置里没有配对信息）时原样返回，绝不把规则清成空串。
    func testEmptyTargetKeepsRules() {
        let result = TimerRule.rebind([rule(oldMac)], to: "   ")
        XCTAssertEqual(result.migrated, 0)
        XCTAssertEqual(result.rules[0].deviceMac, oldMac)
    }

    /// 迁移之后这条规则确实能匹配新 MAC（`matches` 是执行前的判定）。
    func testMigratedRuleMatchesNewMac() {
        let result = TimerRule.rebind([rule(oldMac)], to: newMac)
        XCTAssertTrue(result.rules[0].matches(deviceMac: newMac))
        XCTAssertFalse(result.rules[0].matches(deviceMac: oldMac))
    }
}
