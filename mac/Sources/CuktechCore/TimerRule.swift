import Foundation

/// 本机定时关闭的一条规则（0.2.0 新增，对应 Windows 0.6.1 的 TimerRule）。
///
/// 设备端只认「从现在起多少分钟」（PIID 9~12），没有绝对时刻的概念，所以
/// 「今天 22:30 断开」「每天 23:00 断开」「把四个口一起关掉」这三件事只能由本机
/// 到点去写端口开关（PIID 16）。本机执行的前提是电脑开着、程序在跑。
///
/// 时刻一律按**墙钟**算（`Calendar` + 本机时区），不用开机计时器 ——
/// 睡眠时计时器会停走，醒来就对不上了。
public struct TimerRule: Codable, Equatable, Sendable {

    /// 一次性还是每天重复。
    public enum Kind: String, Codable, Sendable {
        /// 只执行一次，执行完就从规则列表里消失。
        case once
        /// 每天到点执行一次（同一天只响一次）。
        case daily
    }

    /// 错过多久就不补执行了。和 Windows 0.6.1 一致取 2 小时：
    /// 睡个午觉醒来还来得及，睡一整夜那条一次性规则就作废。
    public static let lateLimit: TimeInterval = 2 * 60 * 60

    /// 到点判定的容差。tick 是 30 秒一拍、定时器偶尔会早醒一拍，
    /// 所以「到期前 60 秒内」也算到期。
    public static let earlyTolerance: TimeInterval = 60

    public var id: UUID
    /// 规则绑在哪台充电器上（配对时的 MAC 十六进制串）。
    /// 空串表示「当前连上的那台都算」，老配置里没这个字段时就是空串。
    public var deviceMac: String
    /// 1...4 = 只关这一口（与 `PortData.portName` / `setCountdown` 同一套编号）；
    /// nil = 关全部口。
    public var port: Int?
    public var kind: Kind
    /// 本地时间的小时（0~23）。
    public var hour: Int
    /// 本地时间的分钟（0~59）。
    public var minute: Int
    public var createdAt: Date
    /// 上次真正执行成功的时间。每天规则靠它避免在宽限窗里连响。
    public var lastFiredAt: Date?
    /// 关掉就不执行（菜单里点一下是直接删，不是置 false）。
    public var enabled: Bool

    public init(id: UUID = UUID(), deviceMac: String = "", port: Int? = nil,
                kind: Kind = .once, hour: Int = 22, minute: Int = 30,
                createdAt: Date = Date(), lastFiredAt: Date? = nil, enabled: Bool = true) {
        self.id = id
        self.deviceMac = deviceMac
        self.port = port
        self.kind = kind
        self.hour = min(max(hour, 0), 23)
        self.minute = min(max(minute, 0), 59)
        self.createdAt = createdAt
        self.lastFiredAt = lastFiredAt
        self.enabled = enabled
    }

    // MARK: - 解码

    private enum CodingKeys: String, CodingKey {
        case id, deviceMac, port, kind, hour, minute, createdAt, lastFiredAt, enabled
    }

    /// 手写解码只为容错：少字段给默认值、坏字段退回默认值，
    /// 免得一条坏规则把整份 config.json 判成坏文件（`AppSettings` 那边同一套思路）。
    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = (try? c.decodeIfPresent(UUID.self, forKey: .id)) ?? UUID()
        deviceMac = (try? c.decodeIfPresent(String.self, forKey: .deviceMac)) ?? ""
        // 端口号坏了就当「全部口」，不要把整条规则丢掉
        let storedPort: Int? = try? c.decodeIfPresent(Int.self, forKey: .port)
        port = storedPort.flatMap { (1...4).contains($0) ? $0 : nil }
        kind = (try? c.decodeIfPresent(Kind.self, forKey: .kind)) ?? .once
        let h: Int = (try? c.decodeIfPresent(Int.self, forKey: .hour)) ?? 22
        let m: Int = (try? c.decodeIfPresent(Int.self, forKey: .minute)) ?? 30
        hour = min(max(h, 0), 23)
        minute = min(max(m, 0), 59)
        createdAt = (try? c.decodeIfPresent(Date.self, forKey: .createdAt)) ?? Date()
        let last: Date? = try? c.decodeIfPresent(Date.self, forKey: .lastFiredAt)
        lastFiredAt = last
        enabled = (try? c.decodeIfPresent(Bool.self, forKey: .enabled)) ?? true
    }

    // MARK: - 文案

    /// 「22:30」。手写补零，不走 `String(format:)`：`Int` 在 64 位平台上和 %02d 的
    /// 变参宽度对不齐，宁可自己拼。
    public var timeText: String {
        (hour < 10 ? "0\(hour)" : "\(hour)") + ":" + (minute < 10 ? "0\(minute)" : "\(minute)")
    }

    /// 「只关 C1」/「关全部口」，日志和菜单共用。
    public var actionText: String {
        port.map { "只关 " + PortData.portName($0) } ?? "关全部口"
    }

    /// 菜单里那一行的标题：
    /// 「10 号 Ultra · C1 · 22:30（今天）」「10 号 Ultra · 全部口 · 每天 23:00」。
    public func title(deviceName: String, now: Date = Date(),
                      calendar: Calendar = Calendar.current) -> String {
        let name = deviceName.isEmpty ? "充电器" : deviceName
        let portText = port.map { PortData.portName($0) } ?? "全部口"
        switch kind {
        case .daily:
            return "\(name) · \(portText) · 每天 \(timeText)"
        case .once:
            return "\(name) · \(portText) · \(timeText)（\(dayLabel(now: now, calendar: calendar))）"
        }
    }

    private func dayLabel(now: Date, calendar: Calendar) -> String {
        guard let due = nextDue(after: now, calendar: calendar) else { return "已过期" }
        if calendar.isDate(due, inSameDayAs: now) { return "今天" }
        if let tomorrow = calendar.date(byAdding: .day, value: 1, to: now),
           calendar.isDate(due, inSameDayAs: tomorrow) {
            return "明天"
        }
        let comps = calendar.dateComponents([.month, .day], from: due)
        return "\(comps.month ?? 0) 月 \(comps.day ?? 0) 日"
    }

    // MARK: - 换设备

    /// 重新配对换了设备之后，把这些规则绑的 MAC 迁到新 MAC 上，返回迁移了几条。
    ///
    /// 为什么要迁：`deviceMac` 决定这条规则会不会执行（见 `matches(deviceMac:)`），
    /// 不跟着换的话，重新配对之后「22:30 关 C1」永远不会响 —— 这就是 issue #10 审查里
    /// 「定时规则仍绑旧 MAC」那一条。
    ///
    /// 单设备前提：本程序只认一台充电器，「换了一台」和「同一台重新配对」在配置上
    /// 分不出来，所以一律按「还是这台」处理。`deviceMac` 为空串的规则本来就不绑设备，
    /// 不算迁移也不动它；`newMac` 为空串（配置里没配对信息）时原样返回，绝不清空规则。
    public static func rebind(_ rules: [TimerRule], to newMac: String) -> (rules: [TimerRule], migrated: Int) {
        let target = newMac.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !target.isEmpty else { return (rules, 0) }
        var out = rules
        var migrated = 0
        for i in out.indices {
            let old = out[i].deviceMac
            if old.isEmpty { continue }
            if old.caseInsensitiveCompare(target) == .orderedSame { continue }
            out[i].deviceMac = target
            migrated += 1
        }
        return (out, migrated)
    }

    // MARK: - 到点计算

    /// 这条规则是不是给当前这台充电器的（deviceMac 为空表示「谁都行」）。
    public func matches(deviceMac: String) -> Bool {
        self.deviceMac.isEmpty || self.deviceMac.caseInsensitiveCompare(deviceMac) == .orderedSame
    }

    /// 下一次该执行的时刻；返回 nil 表示「以后不会再执行」（已执行过 / 已作废 / 关掉了）。
    ///
    /// 返回值**可能在过去**：那是「已经错过、但还在 2 小时宽限窗里、得补执行」的那一次。
    /// 调用方拿它跟 now 比：早于 now 就立刻补，晚于 now 就排定时器等它。
    public func nextDue(after now: Date, calendar: Calendar) -> Date? {
        guard enabled else { return nil }
        // 一次性规则执行过就结束了
        if kind == .once && lastFiredAt != nil { return nil }

        switch kind {
        case .once:
            // 锚点定在「创建那条规则的日期 + 钟点」。绝不能按 now 反推：
            // 那样每过一天就顺延一天，一次性规则永远等不到期（Windows 踩过这个坑）。
            guard let sameDay = date(onDayOf: createdAt, calendar: calendar) else { return nil }
            let point = sameDay > createdAt
                ? sameDay
                : (calendar.date(byAdding: .day, value: 1, to: sameDay) ?? sameDay)
            if point >= now { return point }
            // 错过了：2 小时以内补执行，超过就作废
            return now.timeIntervalSince(point) <= Self.lateLimit ? point : nil

        case .daily:
            guard let todayPoint = date(onDayOf: now, calendar: calendar) else { return nil }
            // 今天这一次已经执行过 → 看明天（宽限窗里不连响）
            if let last = lastFiredAt, calendar.isDate(last, inSameDayAs: now) {
                return calendar.date(byAdding: .day, value: 1, to: todayPoint)
            }
            if todayPoint >= now {
                // 刚过午夜：昨天那次可能还在宽限窗里。23:00 的规则在 00:30 醒来时要补执行，
                // 不能因为「明天还没到」就把它跳过去（那样每天都会静悄悄少一次）。
                if let yesterdayPoint = calendar.date(byAdding: .day, value: -1, to: todayPoint),
                   now.timeIntervalSince(yesterdayPoint) <= Self.lateLimit,
                   !(lastFiredAt.map { calendar.isDate($0, inSameDayAs: yesterdayPoint) } ?? false) {
                    return yesterdayPoint
                }
                return todayPoint
            }
            if now.timeIntervalSince(todayPoint) <= Self.lateLimit { return todayPoint }
            return calendar.date(byAdding: .day, value: 1, to: todayPoint)
        }
    }

    /// 这一拍该不该执行。
    ///
    /// - 到点前 `earlyTolerance` 内也算（定时器会早醒一拍）；
    /// - 错过的在 `lateLimit` 内补执行一次；
    /// - 每天规则同一天只响一次。
    public func shouldFire(now: Date, calendar: Calendar) -> Bool {
        guard let due = nextDue(after: now, calendar: calendar) else { return false }
        // 还没到（提前量之外）
        if due > now.addingTimeInterval(Self.earlyTolerance) { return false }
        // 错过太久（nextDue 里一般已经排除了，这里再兜一层，防止 tick 跳了很久）
        if now.timeIntervalSince(due) > Self.lateLimit { return false }
        // 这一次已经执行过（每天规则上一次执行的时刻不早于这一次的到点时刻）
        if let last = lastFiredAt, last >= due.addingTimeInterval(-Self.earlyTolerance) {
            return false
        }
        return true
    }

    /// 一次性规则是不是已经用不着了：执行过，或者错过超过 2 小时。
    /// 每天规则永远不会「作废」。`TimerService` 启动和每拍都拿它清一遍列表。
    public func isExpired(now: Date = Date(), calendar: Calendar = Calendar.current) -> Bool {
        guard kind == .once else { return false }
        if lastFiredAt != nil { return true }
        return nextDue(after: now, calendar: calendar) == nil
    }

    /// 把「某一天」和 hour/minute 拼成一个时刻。
    private func date(onDayOf day: Date, calendar: Calendar) -> Date? {
        var comps = calendar.dateComponents([.year, .month, .day], from: day)
        comps.hour = hour
        comps.minute = minute
        comps.second = 0
        return calendar.date(from: comps)
    }
}
