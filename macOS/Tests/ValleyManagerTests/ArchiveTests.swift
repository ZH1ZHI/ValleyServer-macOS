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

        let refs = try XCTUnwrap(JSONSerialization.jsonObject(with: original) as? [String: [String: String]])
        let latest = backup.appendingPathComponent(try XCTUnwrap(refs["Current"]?["File"]))
        let older = backup.appendingPathComponent(try XCTUnwrap(refs["Previous"]?["File"]))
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
