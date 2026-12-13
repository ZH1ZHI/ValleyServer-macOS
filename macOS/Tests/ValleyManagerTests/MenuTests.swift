import AppKit
import XCTest
@testable import ValleyManager

final class MenuTests: XCTestCase {
    private func status(_ port: Int) throws -> ServerStatus {
        let record = """
        {"worldId":"161a1b13-bf5b-4d39-a30b-6c90c9a2dc10","bind":"127.0.0.1","port":\(port),"online":2,
         "maxPlayers":3,"wallet":"shared","revision":3,"savedRevision":2,"saving":false,"phase":"running",
         "data":"/tmp/example","year":1,"season":1,"day":22,"time":1530,"practice":false}
        """
        return try JSONDecoder().decode(ServerStatus.self, from: Data(record.utf8))
    }

    func testOnlyListeningHostsExposeCountsAndAddress() throws {
        let snapshot = try status(24642)
        let live = MenuSummary(state: .running, status: snapshot)
        XCTAssertEqual(live.count, "1")
        XCTAssertEqual(live.occupancy, "2 / 3 人")
        XCTAssertEqual(live.season, "夏")
        XCTAssertEqual(live.address, "127.0.0.1")
        let custom = MenuSummary(state: .running, status: try status(24643))
        XCTAssertEqual(custom.address, "127.0.0.1:24643")
        for state in [ServerState.idle, .starting, .stopping, .failed, .unresponsive, .stopped] {
            let menu = MenuSummary(state: state, status: snapshot)
            XCTAssertNil(menu.address)
            XCTAssertNil(menu.occupancy)
            XCTAssertNotEqual(menu.count, "1")
        }
        XCTAssertEqual(MenuSummary(state: .unresponsive, status: snapshot).count, "?")
        XCTAssertEqual(MenuSummary(state: .stopped, status: snapshot).count, "0")
    }

    func testUnsavedDraftDoesNotHideRecentFarmsOrDuplicateSelection() {
        let dir = URL(fileURLWithPath: "/tmp/demo")
        let previous = Farm(name: "旧名", directory: dir, existing: true)
        let other = Farm(name: "另一座", directory: dir.appendingPathComponent("b"), existing: true)
        let selected = Farm(name: "新名", directory: dir, existing: true)
        let history = [other, previous]
        XCTAssertEqual(MenuSummary.rows(selected, history), [selected, other])
        let draft = Farm.fresh()
        XCTAssertEqual(MenuSummary.rows(draft, history), history)
        XCTAssertEqual(MenuSummary.rows(draft, history, isActive: true), [draft] + history)
    }
}

final class ManagerWindowTests: XCTestCase {
    @MainActor
    func testClosingLastWindowDoesNotQuitEvenWhenFarmIsIdle() {
        let app = NSApplication.shared
        XCTAssertFalse(ApplicationDelegate().applicationShouldTerminateAfterLastWindowClosed(app))
    }

    @MainActor
    func testClosingReleasesDashboardAndReopensWithSameController() {
        _ = NSApplication.shared
        let delegate = ApplicationDelegate()
        let controller = delegate.session.server
        let first = delegate.prepareWindow()
        XCTAssertNotNil(first.contentView)
        XCTAssertTrue(delegate.prepareWindow() === first)
        first.close()
        XCTAssertNil(delegate.window)
        XCTAssertNil(first.contentView)
        let second = delegate.prepareWindow()
        XCTAssertFalse(first === second)
        XCTAssertNotNil(second.contentView)
        XCTAssertTrue(delegate.session.server === controller)
        second.close()
    }
}
