import CryptoKit
import XCTest
@testable import ValleyManager

@MainActor
final class ArchiveTests: XCTestCase {
    private let files = FileManager.default
    private func waitFor(_ test: () -> Bool) async throws {
        let deadline = ContinuousClock.now + .seconds(15)
        while !test() && ContinuousClock.now < deadline { try await Task.sleep(for: .milliseconds(30)) }
        XCTAssertTrue(test())
    }

    func testManualSaveBackupRestoreAndDamagedGenerations() async throws {
        guard let path = ProcessInfo.processInfo.environment["VALLEY_SERVER_EXECUTABLE"] else {
            throw XCTSkip("Set VALLEY_SERVER_EXECUTABLE")
        }
        let exe = URL(fileURLWithPath: path)
        let root = files.temporaryDirectory.appendingPathComponent("档案 \(UUID())", isDirectory: true)
        let source = root.appendingPathComponent("原档")
        let backups = root.appendingPathComponent("备份")
        let farms = root.appendingPathComponent("恢复")
        let host = ServerController()
        defer {
            host.stop()
            if !host.isActive { try? files.removeItem(at: root) }
        }
        func launch(_ directory: URL) throws {
            let port = try FarmPort.suggest(bind: "127.0.0.1", excluding: [])
            host.start(executable: exe, arguments: ["--data", directory.path, "--port", String(port), "--manager-input"])
        }
        try launch(source)
        try await waitFor { host.state == .running }
        let world = try XCTUnwrap(host.status?.worldId)
        let manifest = source.appendingPathComponent("current.json")
        let initial = try Data(contentsOf: manifest)
        host.saveNow()
        XCTAssertNotNil(host.pendingSave)
        try await waitFor { host.pendingSave == nil }
        XCTAssertEqual(host.manualRevision, host.status?.revision)
        XCTAssertNotEqual(try Data(contentsOf: manifest), initial)
        XCTAssertNil(host.finalRevision)
        XCTAssertEqual(host.state, .running)
        XCTAssertThrowsError(try FarmArchive.copy(source, into: backups, mode: .backup, verifier: exe))
        host.stop()
        try await waitFor { host.state == .stopped }
        let original = try Data(contentsOf: manifest)
        let extra = source.appendingPathComponent("附加/备注")
        try files.createDirectory(at: extra.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data("test".utf8).write(to: extra)
        let backup = try FarmArchive.copy(source, into: backups, mode: .backup, verifier: exe)
        XCTAssertEqual(try FarmArchive.usage(backup), try FarmArchive.usage(source))
        XCTAssertEqual(try Data(contentsOf: backup.appendingPathComponent("附加/备注")), Data("test".utf8))
        let copy = try FarmArchive.copy(backup, into: farms, mode: .restore, verifier: exe)
        XCTAssertEqual(try Data(contentsOf: copy.appendingPathComponent("current.json")), original)
        try launch(copy)
        try await waitFor { host.state == .running }
        XCTAssertEqual(host.status?.worldId, world)
        host.stop()
        try await waitFor { host.state == .stopped }

        let automatic = backup.appendingPathComponent("auto-backup")
        let archive = try Data(contentsOf: automatic.appendingPathComponent("current.json"))
        let rescue = try FarmArchive.copy(automatic, into: root.appendingPathComponent("自动恢复"),
                                          mode: .restore, verifier: exe)
        let restoredData = try Data(contentsOf: rescue.appendingPathComponent("current.json"))
        let restored = try XCTUnwrap(JSONSerialization.jsonObject(with: restoredData) as? [String: Any])
        XCTAssertNil(restored["Automatic"])
        XCTAssertNil(restored["Rotation"])
        try launch(rescue)
        try await waitFor { host.state == .running }
        XCTAssertEqual(host.status?.worldId, world)
        host.stop()
        try await waitFor { host.state == .stopped }
        XCTAssertEqual(try Data(contentsOf: automatic.appendingPathComponent("current.json")), archive)

        let refs = try XCTUnwrap(JSONSerialization.jsonObject(with: original) as? [String: Any])
        func file(_ key: String) throws -> URL {
            let ref = try XCTUnwrap(refs[key] as? [String: String])
            return backup.appendingPathComponent(try XCTUnwrap(ref["File"]))
        }
        let latest = try file("Current")
        let older = try file("Previous")
        try Data("damaged".utf8).write(to: latest)
        func restore(_ approval: String? = nil) throws -> URL {
            try FarmArchive.copy(backup, into: farms, mode: .restore, verifier: exe, approvedPrevious: approval)
        }
        var approval: String?
        XCTAssertThrowsError(try restore()) { approval = ($0 as? FarmArchive.Fallback)?.digest }
        let token = try XCTUnwrap(approval)
        XCTAssertThrowsError(try restore("wrong"))
        XCTAssertEqual(try files.contentsOfDirectory(atPath: farms.path).count, 1)
        let recovered = try restore(token)
        XCTAssertNotEqual(recovered, copy)
        try launch(recovered)
        try await waitFor { host.state == .running }
        XCTAssertEqual(host.status?.worldId, world)
        host.stop()
        try await waitFor { host.state == .stopped }
        try Data("damaged".utf8).write(to: older)
        XCTAssertThrowsError(try restore(token)) { XCTAssertFalse($0 is FarmArchive.Fallback) }
        XCTAssertEqual(try Data(contentsOf: backup.appendingPathComponent("current.json")), original)
        XCTAssertEqual(try Data(contentsOf: manifest), original)
        XCTAssertEqual(try files.contentsOfDirectory(atPath: farms.path).count, 2)
    }

    func testOfflineExpansionAndRestoringBothBackups() async throws {
        let suite = "test.expand.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let session = FarmSession(history: FarmHistory(defaults: defaults))
        guard let exe = session.executable else { throw XCTSkip("Set VALLEY_SERVER_EXECUTABLE") }
        let root = files.temporaryDirectory.appendingPathComponent("扩容 \(UUID())", isDirectory: true)
        let farm = root.appendingPathComponent("农场 '2'")
        let host = session.selected
        let server = host.server
        host.farm.directory = farm
        defer {
            server.stop()
            if !server.isActive { try? files.removeItem(at: root) }
        }
        func start() throws {
            let port = try FarmPort.suggest(bind: "127.0.0.1", excluding: [])
            server.start(executable: exe, arguments: ["--data", farm.path, "--port", String(port),
                                                       "--new-players", "2", "--manager-input"])
        }
        try start()
        try await waitFor { server.state == .running }
        let world = try XCTUnwrap(server.status?.worldId)
        XCTAssertThrowsError(try FarmExpansion.inspect(farm, executable: exe))
        server.stop()
        try await waitFor { server.state == .stopped }
        for count in [2, 4] {
            let plan = try FarmExpansion.inspect(farm, executable: exe)
            XCTAssertEqual(plan.world, UUID(uuidString: world))
            XCTAssertEqual(plan.capacity, count)
            let target = try XCTUnwrap(plan.target)
            XCTAssertEqual(target, count * 2)
            let wrong = FarmExpansion.Plan(world: UUID(), revision: plan.revision, capacity: count)
            XCTAssertThrowsError(try FarmExpansion.expand(wrong, in: farm, executable: exe))
            let backup = try FarmExpansion.expand(plan, in: farm, executable: exe)
            session.recordExpansion(host, players: target, backup: backup)
            XCTAssertEqual(host.lastBackup, backup)
            XCTAssertEqual(FarmHistory(defaults: defaults).items.first?.players, target)
            XCTAssertNil(server.status)
            XCTAssertNil(server.finalRevision)
            XCTAssertThrowsError(try FarmExpansion.expand(plan, in: farm, executable: exe))
            let copy = try FarmArchive.copy(backup, into: root.appendingPathComponent("还原"),
                                            mode: .restore, verifier: exe)
            XCTAssertEqual(try FarmExpansion.inspect(copy, executable: exe), plan)
            try start()
            try await waitFor { server.state == .running }
            XCTAssertEqual(server.status?.maxPlayers, target)
            XCTAssertEqual(server.status?.worldId, world)
            server.stop()
            try await waitFor { server.state == .stopped }
        }
        let full = try FarmExpansion.inspect(farm, executable: exe)
        XCTAssertNil(full.target)
        XCTAssertThrowsError(try FarmExpansion.expand(full, in: farm, executable: exe))
    }

    func testUnsafeSourcesCannotEscapeOrPublish() throws {
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let folder = root.appendingPathComponent("source")
        let output = root.appendingPathComponent("out")
        let verifier = URL(fileURLWithPath: "/usr/bin/false")
        try files.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? files.removeItem(at: root) }
        let pointer = folder.appendingPathComponent("current.json")
        try Data("bad".utf8).write(to: pointer)
        XCTAssertThrowsError(try FarmArchive.copy(folder, into: folder, mode: .restore, verifier: verifier))
        XCTAssertThrowsError(try FarmArchive.copy(folder, into: output, mode: .restore, verifier: verifier))
        // A matching digest alone cannot make arbitrary bytes a valid farm.
        let malformed = Data("{}".utf8)
        let digest = SHA256.hash(data: malformed).map { String(format: "%02X", $0) }.joined()
        let snapshot = folder.appendingPathComponent("snapshot-bad.json")
        try malformed.write(to: snapshot)
        let invalid = ["Current": ["File": snapshot.lastPathComponent, "Sha256": digest]]
        try JSONEncoder().encode(invalid).write(to: pointer)
        XCTAssertThrowsError(try FarmArchive.copy(folder, into: output, mode: .restore, verifier: verifier))
        let link = folder.appendingPathComponent("alias")
        try files.createSymbolicLink(at: link, withDestinationURL: root)
        XCTAssertThrowsError(try FarmArchive.usage(folder))
        XCTAssertThrowsError(try FarmArchive.copy(folder, into: output, mode: .backup, verifier: verifier))
        XCTAssertEqual((try? files.contentsOfDirectory(atPath: output.path)) ?? [], [])
    }
}
