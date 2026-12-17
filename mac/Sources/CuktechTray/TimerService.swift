#if os(macOS)

import Foundation
import CuktechCore
import CuktechBle

/// 本机定时关闭的调度器（0.2.0）。
///
/// 只负责「钟点到点 → 把端口开关写成 0」这一条路线（一次性 / 每天 / 关全部口）。
/// 另一条「N 分钟后断开」是写进充电器的倒计时（PIID 9~12），由设备自己数，
/// 电脑关了也有效，所以不走这里 —— 见 `DeviceSession.setCountdown`。
///
/// 时间一律按墙钟算（`TimerRule.nextDue` 用的是 Calendar，不是开机计时器）：
/// 睡眠时 Timer 不走，醒来要么补执行（错过 2 小时内），要么作废。
final class TimerService {
    /// 到点那一刻没连上，最多等这么久。超过就放弃、写进 `lastProblem`、在菜单里标出来。
    static let pendingLimit: TimeInterval = 5 * 60
    /// 没有更近的到点时，最多睡这么久再算一次。
    static let maxSleep: TimeInterval = 30

    private(set) var rules: [TimerRule]
    /// 最近一次失败原因，菜单状态行会用；成功后清空。
    private(set) var lastProblem: String?

    /// 当前设备的 MAC（`settings.mac`）。空串时只执行没绑设备的规则。
    var deviceMac: String = ""

    var onLog: ((String) -> Void)?
    /// 规则有增删时回调（TrayController 借此写回 config.json）。
    var onRulesChanged: (([TimerRule]) -> Void)?
    /// 任何可能影响菜单的状态变化。
    var onChanged: (() -> Void)?

    private weak var session: DeviceSession?
    private var connected = false
    private var wakeTimer: Timer?
    /// 到点但还没执行成功的规则：id → (什么时候开始等, 本该几点执行)。
    private var pending: [UUID: (since: Date, due: Date)] = [:]
    /// 正在写设备的那一条，避免同一拍重复发起。
    private var firing: Set<UUID> = []
    /// 失败的次数，只为把日志从「每秒一行」压成「第一次 + 每 30 次一行」。
    private var failureCount: [UUID: Int] = [:]
    private var started = false

    init(rules: [TimerRule] = []) {
        self.rules = rules
    }

    // MARK: - 外部接线

    func attach(session: DeviceSession?) {
        self.session = session
    }

    func setConnected(_ value: Bool) {
        let was = connected
        connected = value
        // 刚连上：到点没执行的那几条立刻补上，不用等下一拍
        if value && !was && !pending.isEmpty { step() }
    }

    func start() {
        guard !started else { return }
        started = true
        step()
    }

    func stop() {
        started = false
        wakeTimer?.invalidate()
        wakeTimer = nil
    }

    /// 重新配对换了设备：把规则绑的 MAC 一起迁到新 MAC，返回迁移了几条。
    ///
    /// `deviceMac` 是 `TrayController.start()` 设进来的，重新配对后不跟着换的话，
    /// 判定「这条规则是不是给这台充电器的」会一直对着旧 MAC，规则从此不执行
    /// （issue #10 审查）。单设备前提，所以一律迁到当前 MAC。
    @discardableResult
    func rebind(to newMac: String) -> Int {
        let result = TimerRule.rebind(rules, to: newMac)
        deviceMac = newMac
        guard result.migrated > 0 else {
            onChanged?()
            return 0
        }
        rules = result.rules
        onRulesChanged?(rules)
        step()
        return result.migrated
    }

    // MARK: - 规则增删

    func add(_ rule: TimerRule) {
        rules.append(rule)
        onRulesChanged?(rules)
        let repeatText = rule.kind == .daily ? "每天 " : ""
        onLog?("[timer] add action=\(rule.actionText) when=\(repeatText)\(rule.timeText)")
        step()
    }

    func remove(id: UUID) {
        guard let index = rules.firstIndex(where: { $0.id == id }) else { return }
        let rule = rules.remove(at: index)
        pending.removeValue(forKey: id)
        failureCount.removeValue(forKey: id)
        onRulesChanged?(rules)
        onLog?("[timer] cancel action=\(rule.actionText) when=\(rule.timeText)")
        step()
    }

    func removeAll() {
        guard !rules.isEmpty else { return }
        rules.removeAll()
        pending.removeAll()
        failureCount.removeAll()
        onRulesChanged?(rules)
        onLog?("[timer] cancel all")
        step()
    }

    // MARK: - 状态

    /// 菜单里那一行说明；没有规则时返回 nil（菜单里就不画这行）。
    func statusText(now: Date = Date()) -> String? {
        guard !rules.isEmpty else { return nil }
        if !pending.isEmpty {
            return pending.count == 1
                ? "到点了，正在等设备连上…"
                : "有 \(pending.count) 条到点了，正在等设备连上…"
        }
        if let problem = lastProblem { return problem }
        let calendar = Calendar.current
        let next = rules
            .filter { $0.enabled && $0.matches(deviceMac: deviceMac) }
            .compactMap { rule -> (TimerRule, Date)? in
                guard let due = rule.nextDue(after: now, calendar: calendar) else { return nil }
                return (rule, due)
            }
            .min { $0.1 < $1.1 }
        guard let picked = next else { return nil }
        return "下一个：\(picked.0.title(deviceName: TimerText.deviceName, now: picked.1, calendar: calendar))"
    }

    /// 系统唤醒后调一次：睡过去的这段时间可能已经跨过到点时刻。
    func didWake() { step() }

    // MARK: - 调度

    /// 算一遍：清过期、收到点的、能执行就执行、然后排下一拍。
    /// 只在主线程调用（Timer 与 TrayController 都在主线程）。
    func step() {
        let now = Date()
        let calendar = Calendar.current
        var changed = false

        // 1) 一次性规则：执行过、或者错过太久都不会再执行了，直接删掉并说明
        let dead = rules.filter { rule in
            rule.kind == .once && (rule.lastFiredAt != nil || rule.isExpired(now: now, calendar: calendar))
        }
        for rule in dead {
            rules.removeAll { $0.id == rule.id }
            pending.removeValue(forKey: rule.id)
            failureCount.removeValue(forKey: rule.id)
            let missed = rule.lastFiredAt == nil
            let why = missed ? "错过了超过 2 小时，作废" : "已执行过，从列表移除"
            onLog?("[timer] drop action=\(rule.actionText) when=\(rule.timeText) \(why)")
            if missed { lastProblem = "\(rule.timeText) 那次错过了，已经作废" }
            changed = true
        }
        if changed { onRulesChanged?(rules) }

        // 2) 到点的规则挂进待执行队列
        for rule in rules where rule.enabled && rule.matches(deviceMac: deviceMac) {
            guard pending[rule.id] == nil, !firing.contains(rule.id) else { continue }
            guard rule.shouldFire(now: now, calendar: calendar) else { continue }
            let due = rule.nextDue(after: now, calendar: calendar) ?? now
            pending[rule.id] = (since: now, due: due)
            onLog?("[timer] due action=\(rule.actionText) when=\(rule.timeText)")
            changed = true
        }

        // 3) 等太久的放弃
        let gaveUp = pending.filter { now.timeIntervalSince($0.value.since) > TimerService.pendingLimit }
        for id in gaveUp.map({ $0.key }) {
            pending.removeValue(forKey: id)
            failureCount.removeValue(forKey: id)
            if let rule = rules.first(where: { $0.id == id }) {
                lastProblem = "\(rule.timeText) 没执行：等了 5 分钟还没连上"
                onLog?("[timer] fail action=\(rule.actionText) 等了 5 分钟还没连上，放弃")
            }
            changed = true
        }

        // 4) 连上了就把队头那条写下去
        if fireNextIfPossible() { changed = true }

        if changed { onChanged?() }
        rearm(now: now, calendar: calendar)
    }

    /// 排下一拍：有待执行的每秒来一次（连不上就每秒重试），否则瞄准最近的到点时刻，
    /// 最多 30 秒、最少 0.5 秒。
    private func rearm(now: Date, calendar: Calendar) {
        wakeTimer?.invalidate()
        wakeTimer = nil
        guard started else { return }

        var delay = TimerService.maxSleep
        if !pending.isEmpty {
            delay = 1
        } else {
            let nearest = rules
                .filter { $0.enabled && $0.matches(deviceMac: deviceMac) }
                .compactMap { $0.nextDue(after: now, calendar: calendar) }
                .min()
            if let nearest = nearest {
                delay = min(max(nearest.timeIntervalSince(now), 0.5), TimerService.maxSleep)
            }
        }
        let timer = Timer(timeInterval: delay, repeats: false) { [weak self] _ in
            guard let self = self, self.started else { return }
            self.step()
        }
        RunLoop.main.add(timer, forMode: .common)
        wakeTimer = timer
    }

    /// 把队头那条写下去。返回 true 表示状态有过变化（要重画菜单）。
    private func fireNextIfPossible() -> Bool {
        guard connected, let session = session else { return false }
        guard let id = pending.keys.first(where: { !firing.contains($0) }) else { return false }
        guard let entry = pending[id], let rule = rules.first(where: { $0.id == id }) else {
            pending.removeValue(forKey: id)
            return true
        }
        firing.insert(id)
        // 规则里的 port 是 1~4 / nil（nil = 全部口），DeviceSession 那边是 0~3 / nil
        let target: Int? = rule.port.flatMap { (1...4).contains($0) ? $0 - 1 : nil }
        Task { @MainActor [weak self] in
            var failure: String?
            do {
                try await session.setPortSwitch(port: target, enabled: false)
            } catch {
                failure = "\(error)"
            }
            self?.finishFire(id: id, entry: entry, failure: failure)
        }
        return true
    }

    /// 一次写盘的收尾（主线程）。成功 → 记 lastFiredAt、一次性规则删掉、写回配置；
    /// 失败 → 留在队列里每秒重试，日志只在第 1 次和每 30 次留一行。
    private func finishFire(id: UUID, entry: (since: Date, due: Date), failure: String?) {
        firing.remove(id)
        guard let index = rules.firstIndex(where: { $0.id == id }) else {
            pending.removeValue(forKey: id)
            onChanged?()
            return
        }
        let rule = rules[index]
        if let failure = failure {
            let count = (failureCount[id] ?? 0) + 1
            failureCount[id] = count
            if count == 1 || count % 30 == 0 {
                onLog?("[timer] retry action=\(rule.actionText) 第 \(count) 次没成功：\(failure)")
            }
            lastProblem = "\(rule.timeText) 没成功，正在重试"
            onChanged?()
            return
        }
        // 用「本该执行的那一刻」而不是现在：每天规则靠它判断今天是不是已经响过
        rules[index].lastFiredAt = entry.due
        pending.removeValue(forKey: id)
        failureCount.removeValue(forKey: id)
        lastProblem = nil
        onLog?("[timer] fire action=\(rule.actionText) when=\(rule.timeText)")
        if rule.kind == .once {
            rules.removeAll { $0.id == id }
        }
        onRulesChanged?(rules)
        onChanged?()
        step()
    }
}

#endif
