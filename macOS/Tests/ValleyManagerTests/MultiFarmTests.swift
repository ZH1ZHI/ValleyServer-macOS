import AppKit
import XCTest
@testable import ValleyManager

@MainActor
final class MultiFarmTests: XCTestCase {
    private func wait(_ server: ServerController, _ state: ServerState,
                      file: StaticString = #filePath, line: UInt = #line) async throws {
        let deadline = ContinuousClock.now + .seconds(20)
        while server.isActive && server.state != state && ContinuousClock.now < deadline {
            try await Task.sleep(for: .milliseconds(25))
        }
        XCTAssertEqual(server.state, state, server.errorMessage ?? "", file: file, line: line)
    }

    func testTwoWorldsStayIndependentWhenSelectionAndWindowsChange() async throws {
        let domain = "valley.multi.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: domain))
        defer { defaults.removePersistentDomain(forName: domain) }
        let session = FarmSession(history: FarmHistory(defaults: defaults))
        guard session.executable != nil else { throw XCTSkip("Set VALLEY_SERVER_EXECUTABLE") }
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("双农场 \(UUID())")
        var a = Farm.fresh(in: root)
        a.name = "早春"
        a.port = session.farm.port
        session.select(a)
        let first = session.server
        let firstHost = session.selected
        defer {
            first.stop()
            session.server.stop()
            if !first.isActive && !session.server.isActive { try? FileManager.default.removeItem(at: root) }
        }

        session.launch()
        session.newFarm()
        XCTAssertFalse(first === session.server, "Selecting a draft must not relinquish the previous process")
        if first === session.server {
            first.stop()
            try await wait(first, .stopped)
            return
        }
        XCTAssertNotEqual(session.farm.port, a.port, "Reserve the port before the first ready message")
        session.farm.directory = root.appendingPathComponent("B", isDirectory: true)
        session.farm.name = "夏夜"
        session.farm.separate = true
        session.farm.players = 4
        session.farm.practice = true
        let b = session.farm
        let second = session.server
        let secondHost = session.selected
        defer { second.stop() }
        session.farm.port = a.port
        session.launch()
        XCTAssertFalse(second.isActive)
        XCTAssertTrue(session.problem?.contains("占用") == true)
        session.suggestPort()
        session.launch()
        try await wait(first, .running)
        try await wait(second, .running)
        let one = try XCTUnwrap(first.status), two = try XCTUnwrap(second.status)
        XCTAssertEqual(session.tray.count, "2")
        XCTAssertEqual(session.active.count, 2)
        XCTAssertEqual(session.rows.count, 2)
        XCTAssertEqual(session.livePorts, [one.port, two.port].sorted())
        XCTAssertEqual(firstHost.menu.address, one.port == 24642 ? one.bind : "\(one.bind):\(one.port)")
        XCTAssertEqual(secondHost.menu.address, "\(two.bind):\(two.port)")
        XCTAssertNotEqual(firstHost.menu.address, secondHost.menu.address)
        XCTAssertNotEqual(one.data, two.data)
        XCTAssertNotEqual(one.worldId, two.worldId)
        XCTAssertNotEqual(one.port, two.port)
        XCTAssertFalse(one.practice)
        XCTAssertTrue(two.practice)
        XCTAssertEqual(two.wallet, "separate")
        XCTAssertEqual(session.history.items.count, 2)
        session.select(a)
        XCTAssertTrue(session.server === first)
        XCTAssertEqual(session.farm.name, a.name)
        _ = NSApplication.shared
        let delegate = ApplicationDelegate(session: session)
        delegate.prepareWindow().close()
        XCTAssertNil(delegate.window)
        session.newFarm()
        XCTAssertNotEqual(session.farm.port, b.port)
        XCTAssertNotEqual(session.farm.port, a.port)
        first.stop()
        try await wait(first, .stopped)
        XCTAssertNotNil(first.finalRevision)
        XCTAssertNil(firstHost.menu.address)
        XCTAssertNotNil(secondHost.menu.address)
        XCTAssertEqual(session.tray.count, "1")
        XCTAssertEqual(delegate.tray.count, "1")
        XCTAssertEqual(session.livePorts, [two.port])
        XCTAssertEqual(second.state, .running)
        XCTAssertEqual(second.status?.worldId, two.worldId)
        session.select(a)
        session.launch()
        try await wait(session.server, .running)
        XCTAssertEqual(session.server.status?.worldId, one.worldId)
        session.select(b)
        XCTAssertTrue(session.server === second)
        XCTAssertEqual(session.farm.players, 4)
        second.stop()
        try await wait(second, .stopped)
        XCTAssertEqual(first.state, .running)
        first.stop()
        try await wait(first, .stopped)
        XCTAssertEqual(session.tray.count, "0")
        XCTAssertTrue(session.active.isEmpty)
        XCTAssertEqual(FarmHistory(defaults: defaults).items.count, 2)
    }
}
