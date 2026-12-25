import Foundation
import XCTest
@testable import ValleyManager

final class ServerControllerTests: XCTestCase {
    private let shell = URL(fileURLWithPath: "/bin/sh")
    private let ready = #"@valley {"v":1,"event":"ready","worldId":"839c71ab-49af-4a25-97b8-29189848f890","bind":"127.0.0.1","port":24642,"online":0,"maxPlayers":3,"wallet":"separate","revision":9,"savedRevision":8,"saving":false,"phase":"running","data":"/tmp/Test Farm","year":1,"season":0,"day":2,"time":1230,"practice":true}"#
    private let saved = #"@valley {"v":1,"event":"saved","revision":10,"saveId":"a5b291b5-7bf3-43c6-98fb-8fcbc44cb76d"}"#

    @MainActor
    private func wait(for controller: ServerController, until expected: ServerState,
                      file: StaticString = #filePath, line: UInt = #line) async throws {
        let deadline = ContinuousClock.now + .seconds(12)
        while controller.isActive && controller.state != expected && ContinuousClock.now < deadline {
            try await Task.sleep(for: .milliseconds(20))
        }
        XCTAssertEqual(controller.state, expected, controller.logs.suffix(4).joined(separator: "\n"), file: file, line: line)
    }

    @MainActor
    func testHeartbeatAndShutdownReceiptAreReadBeforeProcessExit() async throws {
        let controller = ServerController()
        let heartbeat = ready.replacingOccurrences(of: "ready", with: "status")
            .replacingOccurrences(of: #""online":0"#, with: #""online":1"#)
            .replacingOccurrences(of: #""savedRevision":8"#, with: #""savedRevision":9"#)
        let script = """
        test "$1" = --status-json || exit 2
        trap 'echo "$receipt"; exit 0' TERM
        receipt='\(saved)'
        echo '\(ready)'
        echo '\(heartbeat)'
        for n in 1 2 3 4 5; do sleep 0.1; done
        """
        controller.start(executable: shell, arguments: ["-c", script, "fixture"])
        try await wait(for: controller, until: .running)
        controller.stop()
        try await wait(for: controller, until: .stopped)
        XCTAssertEqual(controller.status?.online, 1)
        XCTAssertEqual(controller.status?.savedRevision, 9)
        XCTAssertEqual(controller.finalRevision, 10)
        XCTAssertNotNil(controller.savedAt)
        XCTAssertFalse(controller.isActive)
    }

    @MainActor
    func testManualReceiptMustMatchAndCannotConfirmShutdown() async throws {
        let controller = ServerController()
        controller.start(executable: shell, arguments: ["-c", """
            echo '\(ready)'
            read command request
            test "$command" = save || exit 2
            echo '@valley {"v":1,"event":"manualSaved","requestId":"00000000-0000-0000-0000-000000000001","revision":99,"saveId":"a5b291b5-7bf3-43c6-98fb-8fcbc44cb76d"}'
            printf '@valley {"v":1,"event":"manualSaved","requestId":"%s","revision":10,"saveId":"a5b291b5-7bf3-43c6-98fb-8fcbc44cb76d"}\\n' "$request"
            exit 0
            """, "fixture", "--manager-input"])
        try await wait(for: controller, until: .running)
        controller.saveNow()
        try await wait(for: controller, until: .failed)
        XCTAssertEqual(controller.manualRevision, 10)
        XCTAssertNil(controller.finalRevision)
        XCTAssertNil(controller.pendingSave)
        XCTAssertNotNil(controller.errorMessage)
    }

    // Synthetic status streams cover ordering that is difficult to time on a real host.
    @MainActor
    private func manualStream(receipt: Int, heartbeat: Int? = nil, final: Int) async throws -> ServerController {
        let controller = ServerController()
        let update = heartbeat.map { number in
            let line = ready.replacingOccurrences(of: "ready", with: "status")
                .replacingOccurrences(of: #""revision":9"#, with: "\"revision\":\(number)")
            return "echo '\(line)'"
        } ?? ""
        let last = saved.replacingOccurrences(of: #""revision":10"#, with: "\"revision\":\(final)")
        controller.start(executable: shell, arguments: ["-c", """
            echo '\(ready)'
            read command request || exit 2
            \(update)
            printf '@valley {"v":1,"event":"manualSaved","requestId":"%s","revision":\(receipt),"saveId":"a5b291b5-7bf3-43c6-98fb-8fcbc44cb76d"}\\n' "$request"
            echo '\(last)'
            """, "fixture", "--manager-input"])
        try await wait(for: controller, until: .running)
        controller.saveNow()
        let deadline = ContinuousClock.now + .seconds(5)
        while controller.isActive && ContinuousClock.now < deadline {
            try await Task.sleep(for: .milliseconds(20))
        }
        if controller.isActive { controller.stop(); XCTFail("Test host did not exit") }
        return controller
    }

    @MainActor
    func testFinalReceiptCannotRegressBehindConfirmedManualSave() async throws {
        let controller = try await manualStream(receipt: 10, final: 9)
        XCTAssertEqual(controller.manualRevision, 10)
        XCTAssertEqual(controller.state, .failed)
        XCTAssertNil(controller.finalRevision)
        XCTAssertNotNil(controller.errorMessage)

        // Restarting from a previous snapshot begins a new revision history.
        let earlier = saved.replacingOccurrences(of: #""revision":10"#, with: #""revision":9"#)
        controller.start(executable: shell, arguments: ["-c", "echo '\(ready)'; echo '\(earlier)'"])
        try await wait(for: controller, until: .stopped)
        XCTAssertEqual(controller.finalRevision, 9)
    }

    @MainActor
    func testManualReceiptMustCoverRequestButNotFutureHeartbeat() async throws {
        let stale = try await manualStream(receipt: 8, final: 9)
        XCTAssertNil(stale.manualRevision)
        XCTAssertNotNil(stale.manualError)
        XCTAssertEqual(stale.state, .stopped)

        let valid = try await manualStream(receipt: 9, heartbeat: 11, final: 11)
        XCTAssertEqual(valid.manualRevision, 9)
        XCTAssertNil(valid.manualError)
        XCTAssertEqual(valid.finalRevision, 11)
    }

    @MainActor
    func testImmediateStopWaitsForReadySignalHandler() async throws {
        let controller = ServerController()
        controller.start(executable: shell, arguments: ["-c", """
            sleep 0.1
            trap 'echo "$receipt"; exit 0' TERM
            receipt='\(saved)'
            echo '\(ready)'
            for n in 1 2 3 4 5; do sleep 0.1; done
            """])
        controller.stop()
        XCTAssertEqual(controller.state, .stopping)
        try await wait(for: controller, until: .stopped)
        XCTAssertEqual(controller.finalRevision, 10)
    }

    @MainActor
    func testOnlyVerifiedShutdownSucceeds() async throws {
        let staleSave = saved.replacingOccurrences(of: #""revision":10"#, with: #""revision":7"#)
        let unknownSave = saved.replacingOccurrences(of: "a5b291b5-7bf3-43c6-98fb-8fcbc44cb76d", with: "unexpected")
        for script in [
            "echo '\(ready)'; echo '\(staleSave)'",
            "echo '\(ready)'; echo '\(unknownSave)'",
            "echo '\(ready)'; echo 'Shutdown saved revision 3'",
            "echo '\(ready)'; echo '\(saved)'; exit 1",
            "echo '\(ready)'; echo '\(saved)' >&2",
            "echo '\(ready)'; echo '@valley malformed'"
        ] {
            let controller = ServerController()
            controller.start(executable: shell, arguments: ["-c", script])
            try await wait(for: controller, until: .failed)
            XCTAssertNil(controller.finalRevision)
            XCTAssertNotNil(controller.errorMessage)
        }
    }

    @MainActor
    func testTimeoutStillOwnsChildAndPreventsDuplicateStart() async throws {
        let controller = ServerController(timeout: 0.1)
        controller.start(executable: shell, arguments: ["-c", "echo '\(ready)'; sleep 0.5; echo '\(saved)'"])
        try await wait(for: controller, until: .unresponsive)
        XCTAssertTrue(controller.isActive)
        controller.start(executable: shell, arguments: ["-c", "exit 1"])
        try await wait(for: controller, until: .stopped)
        XCTAssertEqual(controller.finalRevision, 10)
    }

    @MainActor
    func testFailureMessageAndLogsAreBounded() async throws {
        let controller = ServerController()
        controller.start(executable: shell, arguments: ["-c", """
            printf '%050000d\\n' 0
            for i in {1..400}; do echo "$i"; done
            echo '@valley {"v":1,"event":"error","message":"world locked"}'
            exit 1
            """])
        try await wait(for: controller, until: .failed)
        XCTAssertEqual(controller.errorMessage, "world locked")
        XCTAssertFalse(controller.logs.isEmpty)
        XCTAssertLessThanOrEqual(controller.logs.count, 200)
        XCTAssertTrue(controller.logs.allSatisfy { $0.count <= 4096 })
    }

    @MainActor
    func testIndependentHostSavesAndReopens() async throws {
        guard let path = ProcessInfo.processInfo.environment["VALLEY_SERVER_EXECUTABLE"] else {
            throw XCTSkip("Set VALLEY_SERVER_EXECUTABLE to a published ValleyServer.Lan executable.")
        }
        let controller = ServerController()
        let data = FileManager.default.temporaryDirectory.appendingPathComponent("试用农场 \(UUID())")
        defer { if !controller.isActive { try? FileManager.default.removeItem(at: data) } }
        let base = ["--data", data.path, "--bind", "127.0.0.1", "--port", String(Int.random(in: 49152...65535))]
        var world: String?
        for flags in [["--new-players", "3", "--new-wallet", "separate", "--new-scenes"], []] {
            if world == nil {
                controller.start(executable: URL(fileURLWithPath: path), arguments: base + flags)
            } else {
                let copy = Farm.command(executable: URL(fileURLWithPath: path), arguments: base)
                controller.start(executable: shell, arguments: ["-c", "exec " + copy + " \"$1\"", "cli"])
            }
            try await wait(for: controller, until: .running)
            let snapshot = controller.status
            let manifest = data.appendingPathComponent("current.json")
            let actualTime = try? manifest.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate
            XCTAssertNotNil(actualTime)
            XCTAssertEqual(controller.savedAt, actualTime, "Show the most recent confirmed save even before any players join")
            controller.stop()
            try await wait(for: controller, until: .stopped)
            let current = try XCTUnwrap(snapshot)
            XCTAssertEqual(current.maxPlayers, 3)
            XCTAssertEqual(current.wallet, "separate")
            XCTAssertTrue(current.practice)
            if let world { XCTAssertEqual(current.worldId, world) }
            world = current.worldId
            XCTAssertNotNil(controller.finalRevision)
        }
    }

    @MainActor
    func testCreatedWorldEntersHistoryWithNoWindowOpen() async throws {
        guard let path = ProcessInfo.processInfo.environment["VALLEY_SERVER_EXECUTABLE"] else {
            throw XCTSkip("A published LAN executable is required.")
        }
        let domain = "test.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: domain))
        defer { defaults.removePersistentDomain(forName: domain) }
        let session = FarmSession(history: FarmHistory(defaults: defaults))
        let delegate = ApplicationDelegate(session: session)
        var first = Farm.fresh(in: FileManager.default.temporaryDirectory)
        first.players = 8
        first.port = String(Int.random(in: 49152...65535))
        session.select(first)
        let controller = session.server
        defer { if !controller.isActive { try? FileManager.default.removeItem(at: first.directory) } }
        controller.start(executable: URL(fileURLWithPath: path), arguments: try first.arguments(interfaces: []))
        try await wait(for: controller, until: .running)
        XCTAssertEqual(delegate.trayState, .running)
        XCTAssertNil(delegate.window)
        let menu = MenuSummary(state: delegate.trayState, status: controller.status)
        XCTAssertEqual(menu.occupancy, "0 / 8 人")
        XCTAssertEqual(menu.address, "127.0.0.1:\(first.port)")
        XCTAssertEqual(controller.status?.players?.count, 8)
        XCTAssertNotNil(controller.status?.sharedGold)
        XCTAssertNotNil(controller.status?.forecast)
        controller.stop()
        try await wait(for: controller, until: .stopped)
        XCTAssertEqual(delegate.trayState, .stopped)
        session.select(.fresh())
        XCTAssertEqual(delegate.trayState, .idle)
        let next = FarmSession(history: FarmHistory(defaults: defaults))
        XCTAssertTrue(next.farm.existing)
        XCTAssertEqual(next.farm.directory, first.directory)
        XCTAssertEqual(next.farm.lastSeason, 0)
    }
}
