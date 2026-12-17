#if os(macOS)

import AppKit
import SwiftUI
import CuktechCore
import CuktechBle

/// 托盘菜单与定时窗口共用的文案。
enum TimerText {
    /// 这个程序只认一款设备，名字写死比从快照里绕一圈省事。
    static let deviceName = "10 号 Ultra"
    /// 设备端倒计时的四档（写进充电器，电脑关了也有效）。
    static let countdownOptions = [15, 30, 60, 120]
}

/// 定时窗口里点「确定」之后要做的那件事。
enum TimerAction {
    /// 写设备端倒计时（单口，PIID 9~12）。
    case deviceCountdown(port: Int, minutes: Int)
    /// 本机到点执行：`port == nil` 就是关全部口。
    case clock(port: Int?, kind: TimerRule.Kind, hour: Int, minute: Int)

    var name: String {
        switch self {
        case .deviceCountdown(let port, let minutes):
            return "\(PortData.portName(port)) \(minutes) 分钟后断电"
        case .clock(let port, let kind, let hour, let minute):
            let when = String(format: "%02d:%02d", hour, minute)
            let what = port.map { PortData.portName($0) } ?? "全部口"
            return "\(kind == .daily ? "每天 " : "") \(when) 关 \(what)".trimmingCharacters(in: .whitespaces)
        }
    }
}

final class TimerModel: ObservableObject {
    enum Mode { case countdown, clock }

    /// nil = 全部口（只能走钟点那条路）。
    @Published var port: Int? = 1
    @Published var mode: Mode = .countdown
    @Published var minutes: Int = 30
    @Published var hour: Int = 22
    @Published var minute: Int = 30
    @Published var daily: Bool = false
    @Published var connected: Bool = false
    @Published var busy: Bool = false
    @Published var error: String?

    var onSubmit: ((TimerAction) -> Void)?
    /// 点「取消」只关窗口，什么也不写。
    var onCancel: (() -> Void)?

    var portText: String { port.map { PortData.portName($0) } ?? "全部口" }

    /// 全部口只能走钟点：设备端倒计时是逐口的（PIID 9~12），没有「一起倒计时」这一说。
    func select(port: Int?) {
        self.port = port
        if port == nil { mode = .clock }
    }

    var action: TimerAction {
        if mode == .countdown, let port = port {
            return .deviceCountdown(port: port, minutes: minutes)
        }
        return .clock(port: port, kind: daily ? .daily : .once, hour: hour, minute: minute)
    }

    var canSubmit: Bool {
        guard !busy else { return false }
        if mode == .countdown { return connected && port != nil }
        return true
    }

    func submit() {
        guard canSubmit else { return }
        busy = true
        error = nil
        onSubmit?(action)
    }
}

struct TimerView: View {
    @ObservedObject var model: TimerModel

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            header
            Divider().opacity(0.25).padding(.vertical, 10)
            VStack(alignment: .leading, spacing: 12) {
                portSection
                modeSection
                if model.mode == .countdown { countdownSection } else { clockSection }
            }
            statusLine.padding(.top, 10)
            Divider().opacity(0.25).padding(.vertical, 10)
            footer
        }
        .padding(16)
        .frame(width: 340)
        .background(Theme.background)
        .preferredColorScheme(.dark)
    }

    private var header: some View {
        HStack(alignment: .top, spacing: 8) {
            VStack(alignment: .leading, spacing: 3) {
                Text("定时关闭").font(.system(size: 15, weight: .semibold)).foregroundColor(Theme.fg)
                Text("单口「N 分钟后」写进充电器，电脑关了也算数；钟点与全部口由这台电脑到点执行")
                    .font(.system(size: 10.5))
                    .foregroundColor(Theme.dim)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 0)
            HStack(spacing: 5) {
                Circle().fill(Theme.color(model.connected ? WattStyle.ok : WattStyle.bad)).frame(width: 7, height: 7)
                Text(model.connected ? "已连接" : "未连接").font(.system(size: 10.5)).foregroundColor(Theme.dim)
            }
            .padding(.top, 3)
        }
    }

    private var portSection: some View {
        section("哪一路", subtitle: "全部口只能走钟点那条路（设备端倒计时是逐口的）") {
            HStack(spacing: 6) {
                ForEach(1...4, id: \.self) { index in
                    chip(PortData.portName(index), on: model.port == index, enabled: true) {
                        model.select(port: index)
                    }
                }
                chip("全部口", on: model.port == nil, enabled: true) {
                    model.select(port: nil)
                }
                Spacer(minLength: 0)
            }
        }
    }

    private var modeSection: some View {
        section("怎么定") {
            HStack(spacing: 6) {
                chip("N 分钟后断开", on: model.mode == .countdown, enabled: model.port != nil) {
                    model.mode = .countdown
                }
                chip("钟点到点", on: model.mode == .clock, enabled: true) {
                    model.mode = .clock
                }
                Spacer(minLength: 0)
            }
        }
    }

    private var countdownSection: some View {
        section("从现在起多久", subtitle: "写进充电器自己数，电脑合盖也有效；0 分钟 = 取消") {
            HStack(spacing: 6) {
                ForEach(TimerText.countdownOptions, id: \.self) { minutes in
                    chip("\(minutes) 分钟", on: model.minutes == minutes, enabled: true) {
                        model.minutes = minutes
                    }
                }
                chip("取消（0）", on: model.minutes == 0, enabled: true) {
                    model.minutes = 0
                }
                Spacer(minLength: 0)
            }
        }
    }

    private var clockSection: some View {
        section("几点", subtitle: "由这台电脑执行，到点前电脑得开着、程序得在跑；睡过头 2 小时内补执行") {
            HStack(spacing: 6) {
                picker("\(model.hour) 时", values: Array(0...23), current: model.hour, suffix: "时") { v in
                    model.hour = v
                }
                picker(String(format: "%02d 分", model.minute), values: Array(stride(from: 0, to: 60, by: 5)),
                       current: model.minute, suffix: "分") { v in
                    model.minute = v
                }
                Spacer(minLength: 0)
                chip("一次性", on: !model.daily, enabled: true) { model.daily = false }
                chip("每天", on: model.daily, enabled: true) { model.daily = true }
            }
        }
    }

    @ViewBuilder
    private var statusLine: some View {
        if let error = model.error {
            Text(error).font(.system(size: 10)).foregroundColor(Theme.bad).fixedSize(horizontal: false, vertical: true)
        } else if model.busy {
            HStack(spacing: 5) {
                ProgressView().controlSize(.mini)
                Text("正在写…").font(.system(size: 10)).foregroundColor(Theme.dim)
            }
        } else {
            Text(model.mode == .countdown
                 ? "\(model.portText) · \(model.minutes) 分钟后断电（充电器执行）"
                 : "\(model.portText) · \(model.daily ? "每天" : "今天") \(String(format: "%02d:%02d", model.hour, model.minute)) 断电（本机执行）")
                .font(.system(size: 10))
                .foregroundColor(Theme.dim)
                .lineLimit(2)
        }
    }

    private var footer: some View {
        HStack(spacing: 8) {
            Spacer(minLength: 0)
            Button(action: { model.onCancel?() }) {
                Text("取消")
                    .font(.system(size: 11))
                    .foregroundColor(Theme.dim)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 6)
            }
            .buttonStyle(.plain)

            Button(action: { model.submit() }) {
                Text(submitTitle)
                    .font(.system(size: 11, weight: .medium))
                    .foregroundColor(Theme.background)
                    .padding(.horizontal, 13)
                    .padding(.vertical, 6)
                    .background(RoundedRectangle(cornerRadius: 7).fill(Theme.ok))
            }
            .buttonStyle(.plain)
            .keyboardShortcut(.defaultAction)
            .disabled(!model.canSubmit)
            .opacity(model.canSubmit ? 1 : 0.45)
        }
    }

    private var submitTitle: String {
        if model.mode == .countdown {
            return model.minutes == 0 ? "取消这一路的倒计时" : "定上倒计时"
        }
        return model.daily ? "定上，每天到点断开" : "定上，到点断一次"
    }

    // MARK: - 小零件（与设备设置窗口同一套观感）

    private func section<C: View>(_ title: String, subtitle: String? = nil,
                                  @ViewBuilder content: () -> C) -> some View {
        VStack(alignment: .leading, spacing: 7) {
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.system(size: 10.5, weight: .medium)).foregroundColor(Theme.dim.opacity(0.85))
                if let subtitle = subtitle {
                    Text(subtitle).font(.system(size: 9)).foregroundColor(Theme.dim.opacity(0.6))
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            HStack(spacing: 0) { content() }
                .padding(.horizontal, 10)
                .padding(.vertical, 9)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(RoundedRectangle(cornerRadius: 9).fill(Theme.card))
        }
    }

    private func chip(_ title: String, on: Bool, enabled: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 10, weight: on ? .semibold : .regular))
                .foregroundColor(on ? Theme.fg : Theme.dim)
                .lineLimit(1)
                .fixedSize(horizontal: true, vertical: false)
                .padding(.horizontal, 6)
                .padding(.vertical, 3)
                .background(RoundedRectangle(cornerRadius: 6).fill(on ? Theme.cardOn : Color.white.opacity(0.03)))
                .overlay(RoundedRectangle(cornerRadius: 6).stroke(on ? Theme.ok.opacity(0.55) : Color.clear, lineWidth: 1))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .disabled(!enabled)
        .opacity(enabled || on ? 1 : 0.4)
    }

    /// 时/分这类长列表用自弹 NSMenu：SwiftUI 的 Menu 在窗口还没成为 key window 时第一下点不开。
    private func picker(_ title: String, values: [Int], current: Int, suffix: String,
                        set: @escaping (Int) -> Void) -> some View {
        Button(action: { popUp(values: values, current: current, suffix: suffix, set: set) }) {
            Text(title)
                .font(.system(size: 10))
                .foregroundColor(Theme.fg)
                .lineLimit(1)
                .fixedSize(horizontal: true, vertical: false)
                .padding(.horizontal, 6)
                .padding(.vertical, 3)
                .background(RoundedRectangle(cornerRadius: 6).fill(Theme.cardOn))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }

    private func popUp(values: [Int], current: Int, suffix: String, set: @escaping (Int) -> Void) {
        let menu = NSMenu()
        menu.autoenablesItems = false
        menu.appearance = NSAppearance(named: .darkAqua)
        let target = PickIntTarget { v in set(v) }
        for v in values {
            let item = NSMenuItem(title: "\(v) \(suffix)", action: #selector(PickIntTarget.pick(_:)), keyEquivalent: "")
            item.target = target
            item.representedObject = v
            item.state = v == current ? .on : .off
            menu.addItem(item)
        }
        let p = NSEvent.mouseLocation
        menu.popUp(positioning: nil, at: NSPoint(x: p.x - 6, y: p.y - 6), in: nil)
    }
}

// MARK: - 窗口

final class TimerController: NSObject, NSWindowDelegate {
    static let shared = TimerController()

    let model = TimerModel()
    /// 两个都是弱引用：会话随「重新配对」重建，服务由 TrayController 持有。
    private weak var session: DeviceSession?
    private weak var service: TimerService?
    private var window: NSWindow?
    private var hosting: NSHostingView<TimerView>?
    var onLog: ((String) -> Void)?

    override init() {
        super.init()
        model.onSubmit = { [weak self] action in self?.perform(action) }
        model.onCancel = { [weak self] in self?.close() }
    }

    func attach(session: DeviceSession?) {
        self.session = session
    }

    func attach(service: TimerService?) {
        self.service = service
    }

    func setConnected(_ connected: Bool) {
        if model.connected != connected { model.connected = connected }
    }

    /// `preselectPort` 是 1~4（面板控制页点接口名进来的那条路）；nil 表示沿用上次选的。
    func show(preselectPort: Int? = nil) {
        if let port = preselectPort { model.select(port: port) }
        if model.port == nil { model.mode = .clock }
        model.error = nil
        model.busy = false

        let firstTime = window == nil
        let win = window ?? makeWindow()
        window = win
        if firstTime { win.center() }
        win.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        fitWindow()
    }

    // MARK: - 再次点 Dock / 访达图标

    /// 这个窗口现在是不是摆在用户眼前（`TrayController.handleReopen` 用它决定要不要抢戏）。
    var isWindowVisible: Bool { window?.isVisible ?? false }

    /// 把窗口顶到前面：只前置，不重置表单（`show()` 会改 model 里的端口 / 模式）。
    func bringToFront() {
        guard let win = window else { return }
        NSApp.activate(ignoringOtherApps: true)
        win.makeKeyAndOrderFront(nil)
    }

    private func close() {
        window?.orderOut(nil)
    }

    private func makeWindow() -> NSWindow {
        let host = FirstMouseHostingView(rootView: TimerView(model: model))
        hosting = host
        host.layoutSubtreeIfNeeded()
        let fit = host.fittingSize
        let size = NSSize(width: max(fit.width, 340), height: max(fit.height, 1))

        let win = NSWindow(contentRect: NSRect(origin: .zero, size: size),
                           styleMask: [.titled, .closable, .fullSizeContentView],
                           backing: .buffered,
                           defer: false)
        win.titleVisibility = .hidden
        win.titlebarAppearsTransparent = true
        win.isReleasedWhenClosed = false
        win.isMovableByWindowBackground = true
        win.level = .floating
        win.collectionBehavior = [.moveToActiveSpace]
        win.delegate = self
        win.contentView = host
        return win
    }

    /// 顶边不动地贴合内容高度（和设备设置窗口同一套算法）。
    private func fitWindow() {
        guard let win = window, let host = hosting else { return }
        host.layoutSubtreeIfNeeded()
        let needed = host.fittingSize.height
        guard needed > 1, abs(needed - win.frame.height) > 0.5 else { return }
        let anchor = NSPoint(x: win.frame.minX, y: win.frame.maxY)
        let width = max(win.frame.width, 340)
        win.setFrame(NSRect(x: anchor.x, y: anchor.y - needed, width: width, height: needed),
                     display: true, animate: false)
    }

    // MARK: - 动作

    private func perform(_ action: TimerAction) {
        switch action {
        case .deviceCountdown(let port, let minutes):
            guard let session = session else {
                model.busy = false
                model.error = "还没连上充电器"
                fitWindow()
                return
            }
            Task { @MainActor in
                do {
                    try await session.setCountdown(port: port, minutes: minutes)
                    self.onLog?("[timer] device countdown port=\(PortData.portName(port)) minutes=\(minutes)")
                    self.model.busy = false
                    self.close()
                } catch {
                    self.onLog?("[timer] device countdown 失败：\(error)")
                    self.model.error = "\(action.name)：\(error)"
                    self.model.busy = false
                    self.fitWindow()
                }
            }
        case .clock(let port, let kind, let hour, let minute):
            guard let service = service else {
                model.busy = false
                model.error = "定时服务还没准备好，重开一次程序试试"
                fitWindow()
                return
            }
            let rule = TimerRule(deviceMac: service.deviceMac, port: port, kind: kind,
                                 hour: hour, minute: minute)
            service.add(rule)
            onLog?("[timer] add \(action.name)")
            model.busy = false
            close()
        }
    }
}

#endif
