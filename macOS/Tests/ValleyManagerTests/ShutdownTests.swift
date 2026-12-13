import XCTest
@testable import ValleyManager

@MainActor
final class ShutdownTests: XCTestCase {
    private func waitFor(_ state: ServerState, on host: FarmInstance) async throws {
        let deadline = ContinuousClock.now + .seconds(15)
        while host.server.isActive && host.server.state != state && ContinuousClock.now < deadline {
            try await Task.sleep(for: .milliseconds(25))
        }
        XCTAssertEqual(host.server.state, state, host.server.errorMessage ?? "")
    }

    func testFailureInOneRealWorldDoesNotLoseOtherReceiptOrPreventRestart() async throws {
        let domain = "valley.shutdown.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: domain))
        defer { defaults.removePersistentDomain(forName: domain) }
        let session = FarmSession(history: FarmHistory(defaults: defaults))
        guard session.executable != nil else { throw XCTSkip("Set VALLEY_SERVER_EXECUTABLE") }
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent("shutdown-\(UUID())")
        defer {
            for host in session.active { host.server.stop() }
            if session.active.isEmpty { try? files.removeItem(at: root) }
        }
        XCTAssertFalse(session.stopAll(confirming: []))
        session.farm.directory = root.appendingPathComponent("a")
        session.farm.name = "晴天"
        let good = session.selected
        session.launch()
        try await waitFor(.running, on: good)
        let firstWorld = try XCTUnwrap(good.live?.worldId)
        let stale = session.shutdownPlan
        session.newFarm()
        session.farm.directory = root.appendingPathComponent("b")
        session.farm.name = "雨天"
        let bad = session.selected
        session.launch()
        try await waitFor(.running, on: bad)
        session.newFarm()
        XCTAssertFalse(session.stopAll(confirming: stale))
        let plan = session.shutdownPlan
        XCTAssertEqual(plan.map(\.name), ["晴天", "雨天"])
        XCTAssertEqual(plan.map(\.online), [0, 0])
        XCTAssertEqual(plan.map(\.port), [good.farm.port, bad.farm.port])
        XCTAssertEqual(session.tray.count, "2")
        XCTAssertTrue(session.shutdownResults.isEmpty)

        // Only disturb the disposable test world's manifest. The host will refuse to
        // commit over orphaned snapshots. No permissions or app-owned saves change.
        let manifest = root.appendingPathComponent("b/current.json")
        let backup = root.appendingPathComponent("b/fixture.json")
        try files.moveItem(at: manifest, to: backup)
        XCTAssertTrue(session.stopAll(confirming: plan))
        XCTAssertTrue(session.shutdownPending)
        XCTAssertFalse(session.stopAll(confirming: session.shutdownPlan))
        try await waitFor(.failed, on: bad)
        try await waitFor(.stopped, on: good)
        let revision = try XCTUnwrap(good.server.finalRevision)
        let error = try XCTUnwrap(bad.server.errorMessage)
        XCTAssertFalse(error.isEmpty)
        XCTAssertNil(bad.server.finalRevision)
        XCTAssertFalse(session.shutdownPending)
        XCTAssertTrue(session.active.isEmpty)
        XCTAssertEqual(session.shutdownResults.map(\.outcome), [.saved(revision), .failed(error)])
        let report = session.shutdownResults
        session.select(good)
        session.launch()
        try await waitFor(.running, on: good)
        XCTAssertEqual(good.live?.worldId, firstWorld)
        XCTAssertEqual(good.live?.savedRevision, revision)
        XCTAssertEqual(session.shutdownResults, report)
        XCTAssertTrue(session.stopAll(confirming: session.shutdownPlan))
        try await waitFor(.stopped, on: good)
        XCTAssertEqual(session.shutdownResults.map(\.id), [good.id])
        XCTAssertEqual(session.shutdownResults.first?.outcome, .saved(revision))
    }

    func testTimeoutIsNotSuccessAndLateReceiptCanResolveIt() {
        var entry = ShutdownEntry(id: UUID(), name: "山谷", port: "24643", online: nil)
        entry.update(state: .unresponsive, revision: nil, error: nil)
        XCTAssertEqual(entry.outcome, .unresponsive)
        entry.update(state: .stopped, revision: 18, error: nil)
        XCTAssertEqual(entry.outcome, .saved(18))
        entry.update(state: .failed, revision: nil, error: "another run")
        XCTAssertEqual(entry.outcome, .saved(18))
    }

    func testMissingReceiptNeverShowsSuccess() {
        var entry = ShutdownEntry(id: UUID(), name: "海边", port: "24642", online: 2)
        entry.update(state: .stopped, revision: nil, error: nil)
        guard case .failed = entry.outcome else { return XCTFail("Unconfirmed save") }
    }
}
