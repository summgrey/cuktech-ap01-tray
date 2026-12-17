#if canImport(CoreBluetooth)
import XCTest
import Foundation
@testable import CuktechBle

/// 「系统里已连接的 FE95 该不该接管」的回归测试（issue #10 审查）。
///
/// 起因：`retrieveConnectedPeripherals` 里恰好一台 FE95、而配置里存过的 identifier
/// 又不在列表里时，旧代码会把这**另一台**小米设备（手环 / 温湿度计）接管下来：
/// 连上之后认证必然失败，而 `finishConnect` 还会把它的 identifier 写进 config.json，
/// 于是下一次启动继续去认这台错设备。
///
/// 判定逻辑抽在 `CBMibleLink.pickAdoptable(preferred:connected:)` 里，这里只测纯逻辑。
final class AdoptableDeviceTests: XCTestCase {

    /// 配置里存过的那台设备。
    private let saved = UUID(uuidString: "11111111-1111-1111-1111-111111111111")!
    /// 系统里另外连着的、不相干的那台 FE95 设备。
    private let other = UUID(uuidString: "22222222-2222-2222-2222-222222222222")!

    /// 保存过的那台就在列表里 → 认它（哪怕列表里还有别的设备）。
    func testPrefersSavedIdentifier() {
        XCTAssertEqual(CBMibleLink.pickAdoptable(preferred: saved, connected: [other, saved]), saved)
        XCTAssertEqual(CBMibleLink.pickAdoptable(preferred: saved, connected: [saved]), saved)
    }

    /// 保存过的那台不在列表里 → 谁都不接管（必须去扫描并按广播 MAC 核对），
    /// 哪怕列表里只有另一台。这一条就是 issue #10 的那个 bug。
    func testDoesNotAdoptOtherDeviceWhenSavedOneIsMissing() {
        XCTAssertNil(CBMibleLink.pickAdoptable(preferred: saved, connected: [other]))
    }

    /// 没保存过 identifier（首次配对 / 老配置）：只有唯一一台才敢接管。
    func testAdoptsOnlySingleDeviceWhenNothingSaved() {
        XCTAssertEqual(CBMibleLink.pickAdoptable(preferred: nil, connected: [other]), other)
        XCTAssertNil(CBMibleLink.pickAdoptable(preferred: nil, connected: [other, saved]))
        XCTAssertNil(CBMibleLink.pickAdoptable(preferred: nil, connected: []))
    }

    /// 列表空着时一律不接管，不管有没有存过 identifier。
    func testNeverAdoptsWhenNothingConnected() {
        XCTAssertNil(CBMibleLink.pickAdoptable(preferred: nil, connected: []))
        XCTAssertNil(CBMibleLink.pickAdoptable(preferred: saved, connected: []))
    }
}
#endif
