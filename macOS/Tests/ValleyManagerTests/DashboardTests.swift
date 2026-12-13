import Foundation
import XCTest
@testable import ValleyManager

final class DashboardTests: XCTestCase {
    private func snapshot(_ fields: String = "", wallet: String = "shared") throws -> ServerStatus {
        let json = """
        {"worldId":"123", "data":"/tmp/test", "bind":"127.0.0.1", "port":24642,
         "wallet":"\(wallet)", "phase":"running", "online":1, "maxPlayers":2,
         "revision":10, "savedRevision":9, "year":2, "season":3, "day":28,
         "time":610, "saving":false, "practice":false \(fields)}
        """
        return try JSONDecoder().decode(ServerStatus.self, from: Data(json.utf8))
    }

    func testOnlyLiveSnapshotsArePresented() throws {
        let status = try snapshot()
        for phase in [ServerState.idle, .starting, .unresponsive, .stopping, .failed, .stopped] {
            XCTAssertNil(FarmDashboard(status, state: phase))
        }
        XCTAssertNil(FarmDashboard(nil, state: .running))
        let live = try XCTUnwrap(FarmDashboard(status, state: .running))
        XCTAssertEqual(live.date, "第 2 年 · 冬 28 日  06:10")
        XCTAssertEqual(live.slots.count, 2)
        XCTAssertTrue(live.slots.allSatisfy { $0.online == nil })
        XCTAssertEqual(live.luck, "—")
        XCTAssertEqual(live.weather.title, "—")
        XCTAssertEqual(live.wallet, "—")
    }

    func testSharedWalletAppearsOnceAndSignedLuckPreservesThousandths() throws {
        let status = try snapshot("""
        , "sharedGold":500, "weather":"snow", "forecast":"rain", "luck":0.001,
          "players":[{"slot":1,"online":true,"name":"山谷","location":"Town","gold":500},
                     {"slot":2,"online":false,"name":"小屋"}]
        """)
        let live = try XCTUnwrap(FarmDashboard(status, state: .running))
        XCTAssertEqual(live.weather.title, "小雪")
        XCTAssertEqual(live.forecast.title, "下雨")
        XCTAssertEqual(live.luck, "+0.001")
        XCTAssertEqual(live.wallet, "500g")
        XCTAssertEqual(live.slots.first?.place, "城镇")
        XCTAssertTrue(live.slots.allSatisfy { $0.balance == nil })
    }

    func testSplitPursesFollowSlotsAndOfflinePlayerHasNoLiveLocation() throws {
        let status = try snapshot("""
        , "luck":-0.034, "sharedGold":999,
          "players":[{"slot":2,"online":false,"name":"乙","location":"Farm","gold":0},
                     {"slot":1,"online":true,"name":"甲","location":"UndergroundMine2","gold":57}]
        """, wallet: "separate")
        let live = try XCTUnwrap(FarmDashboard(status, state: .running))
        XCTAssertEqual(live.wallet, "独立分账")
        XCTAssertEqual(live.luck, "-0.034")
        XCTAssertEqual(live.slots.map(\.name), ["甲", "乙"])
        XCTAssertEqual(live.slots.map(\.balance), ["57g", "0g"])
        XCTAssertEqual(live.slots.map(\.place), ["矿井 2 层", "离线"])
    }
}
