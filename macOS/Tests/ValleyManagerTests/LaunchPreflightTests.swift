import Foundation
import XCTest
@testable import ValleyManager

@MainActor
final class LaunchPreflightTests: XCTestCase {
    private func wait(_ server: ServerController, for state: ServerState,
                      file: StaticString = #filePath, line: UInt = #line) async throws {
        let deadline = ContinuousClock.now + .seconds(15)
        while server.isActive && server.state != state && ContinuousClock.now < deadline {
            try await Task.sleep(for: .milliseconds(25))
        }
        XCTAssertEqual(server.state, state, server.errorMessage ?? "", file: file, line: line)
    }

    func testExternalHostConflictsAndRetryAfterBindRace() async throws {
        let domain = "valley.preflight.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: domain))
        defer { defaults.removePersistentDomain(forName: domain) }
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("端口测试 \(UUID())")
        let library = FarmHistory(defaults: defaults)
        let owner = FarmSession(history: library)
        let guest = FarmSession(history: library)
        guard let executable = owner.executable else { throw XCTSkip("Set VALLEY_SERVER_EXECUTABLE") }
        defer {
            owner.server.stop()
            guest.server.stop()
            if !owner.server.isActive && !guest.server.isActive { try? FileManager.default.removeItem(at: root) }
        }

        // Prepare a valid command, then let another host take its port before the actual bind.
        var original = Farm.fresh(in: root)
        original.port = owner.farm.port
        owner.select(original)
        var retry = Farm.fresh(in: root)
        retry.port = original.port
        retry.players = 4
        retry.separate = true
        let lateLaunch = try retry.arguments(interfaces: [])
        owner.launch()
        try await wait(owner.server, for: .running)
        let live = try XCTUnwrap(owner.server.status)
        let next = FarmSession(history: library)
        XCTAssertNotEqual(next.farm.port, original.port, "A fresh draft should skip the busy port")
        guest.newFarm()
        XCTAssertEqual(guest.farm.port, next.farm.port)
        XCTAssertNotEqual(guest.farm.directory, next.farm.directory)

        // Neither conflict should launch a child, create an empty world or touch the owner.
        guest.select(retry)
        guest.launch()
        XCTAssertTrue(guest.problem?.contains("UDP") == true)
        XCTAssertEqual(guest.farm.port, original.port, "Do not rewrite a manually selected port")
        XCTAssertFalse(guest.server.isActive)
        if guest.server.isActive { try await wait(guest.server, for: .failed) }
        XCTAssertFalse(FileManager.default.fileExists(atPath: retry.directory.path))
        var duplicate = owner.farm
        duplicate.port = next.farm.port
        guest.select(duplicate)
        guest.launch()
        XCTAssertTrue(guest.problem?.contains("目录") == true)
        XCTAssertFalse(guest.server.isActive)
        if guest.server.isActive { try await wait(guest.server, for: .failed) }
        XCTAssertEqual(owner.server.state, .running)

        guest.select(retry)
        guest.server.start(executable: executable, arguments: lateLaunch)
        try await wait(guest.server, for: .failed)
        XCTAssertNil(guest.server.status)
        XCTAssertTrue(guest.farm.existing)
        let directory = guest.farm.directory
        let manifest = try JSONDecoder().decode(Manifest.self, from: Data(contentsOf: directory.appendingPathComponent("current.json")))
        let snapshot = try JSONDecoder().decode(World.self, from: Data(contentsOf: directory.appendingPathComponent(manifest.Current.File)))
        XCTAssertFalse(try guest.farm.arguments(interfaces: []).contains { $0.hasPrefix("--new-") })
        guest.suggestPort()
        XCTAssertEqual(guest.farm.port, next.farm.port)
        guest.launch()
        try await wait(guest.server, for: .running)
        let resumed = try XCTUnwrap(guest.server.status)
        XCTAssertEqual(resumed.worldId.lowercased(), snapshot.WorldId.lowercased())
        XCTAssertNotEqual(resumed.worldId, live.worldId)
        XCTAssertNotEqual(resumed.port, live.port)
        XCTAssertEqual(resumed.maxPlayers, 4)
        XCTAssertEqual(resumed.wallet, "separate")
        XCTAssertEqual(guest.farm.directory.standardizedFileURL.path, directory.standardizedFileURL.path)
        XCTAssertEqual(owner.server.status?.worldId, live.worldId)
        guest.server.stop()
        try await wait(guest.server, for: .stopped)
        XCTAssertEqual(owner.server.state, .running)
        owner.server.stop()
        try await wait(owner.server, for: .stopped)
    }

    private struct Manifest: Decodable {
        struct Entry: Decodable { let File: String }
        let Current: Entry
    }
    private struct World: Decodable { let WorldId: String }
}
