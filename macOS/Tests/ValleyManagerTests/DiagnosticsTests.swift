import Foundation
import XCTest
@testable import ValleyManager

@MainActor
final class DiagnosticsTests: XCTestCase {
    private let ready = #"""
    @valley {"v":1,"event":"ready","worldId":"private-world","data":"/tmp/private-path","bind":"10.42.42.42","port":40123,"online":1,"maxPlayers":2,"revision":23,"savedRevision":21,"saving":false,"wallet":"private-wallet","phase":"private-phase","year":1,"season":0,"day":10,"time":800,"practice":false,"weather":"private-weather","sharedGold":345678,"players":[{"name":"private-player","slot":1,"online":true,"location":"private-map","gold":567890}]}
    """#

    private func object(_ report: Diagnostics) throws -> [String: Any] {
        let data = try report.encoded()
        let text = String(decoding: data, as: UTF8.self)
        for value in ["private", "10.42.", "40123", "345678", "567890", "https:", "/tmp/", "秘密"] {
            XCTAssertFalse(text.contains(value), "Unexpected free text: \(value)")
        }
        return try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
    }

    private func wait(_ host: FarmInstance, _ state: ServerState) async throws {
        let limit = ContinuousClock.now + .seconds(5)
        while host.server.state != state && ContinuousClock.now < limit {
            try await Task.sleep(for: .milliseconds(20))
        }
        XCTAssertEqual(host.server.state, state)
    }

    func testAllowlistAndFrozenPreview() async throws {
        let host = FarmInstance(Farm(name: "秘密", directory: URL(fileURLWithPath: "/tmp/private-path"),
                                     bind: "10.42.42.42", port: "40123"))
        host.server.start(executable: URL(fileURLWithPath: "/bin/sh"), arguments: [
            "-c", "echo 'https://private-log'; echo '\(ready)'; sleep 1; exit 1"
        ])
        defer { host.server.stop() }
        try await wait(host, .running)
        XCTAssertTrue(host.server.logs.contains("https://private-log"))
        let snapshot = Diagnostics(host: host, activeHosts: 2)
        let row = try object(snapshot)
        XCTAssertEqual(row["activeHosts"] as? Int, 2)
        XCTAssertEqual(row["state"] as? String, "running")
        XCTAssertEqual(row["configuredNetwork"] as? String, "lan")
        XCTAssertEqual(row["configuredPort"] as? String, "custom")
        let live = try XCTUnwrap(row["live"] as? [String: Any])
        XCTAssertEqual(live["online"] as? Int, 1)
        XCTAssertEqual(live["capacity"] as? Int, 2)
        XCTAssertEqual(live["phase"] as? String, "unknown")
        XCTAssertEqual(live["unsavedChanges"] as? Bool, true)
        let before = try snapshot.encoded()
        try await wait(host, .failed)
        XCTAssertEqual(try snapshot.encoded(), before)
        let failed = try object(Diagnostics(host: host, activeHosts: 0))
        XCTAssertNil(failed["live"])
        XCTAssertTrue(try XCTUnwrap(Diagnostics(host: host, activeHosts: 0).guidance).contains("备份"))
        XCTAssertEqual(failed["problem"] as? String, "unexpectedExit")
    }

    func testStartupErrorNeverIncludesRawMessage() async throws {
        let host = FarmInstance(Farm.fresh())
        host.server.start(executable: URL(fileURLWithPath: "/bin/sh"), arguments: [
            "-c", #"echo '@valley {"v":1,"event":"error","message":"private-error 秘密"}'; exit 1"#
        ])
        try await wait(host, .failed)
        XCTAssertEqual(host.server.errorMessage, "private-error 秘密")
        let row = try object(Diagnostics(host: host, activeHosts: 0))
        XCTAssertTrue(try XCTUnwrap(Diagnostics(host: host, activeHosts: 0).guidance).contains("完整解压"))
        XCTAssertEqual(row["problem"] as? String, "startupFailed")
        XCTAssertNil(row["live"])
    }

    func testGuidanceIsFrozenAndExcludedFromExport() throws {
        let host = FarmInstance(Farm.fresh())
        func preview() throws -> DiagnosticExport {
            try DiagnosticExport(Diagnostics(host: host, activeHosts: 0))
        }
        XCTAssertNil(try preview().guidance)
        host.problem = "private-error 秘密"
        host.farm.bind = "private-address"
        host.farm.port = "private-port"
        let first = try preview()
        host.farm.bind = "127.0.0.1"
        let second = try preview()
        host.farm.port = "24642"
        host.farm.autosave = "-3"
        let third = try preview()
        XCTAssertTrue(try XCTUnwrap(first.guidance).contains("监听地址"))
        XCTAssertTrue(try XCTUnwrap(second.guidance).contains("查找空闲端口"))
        XCTAssertTrue(try XCTUnwrap(third.guidance).contains("自动保存间隔"))
        for report in [first, second, third] {
            let suggestion = try XCTUnwrap(report.guidance)
            XCTAssertFalse(suggestion.contains("private"))
            XCTAssertFalse(suggestion.contains("秘密"))
            let text = String(decoding: report.data, as: UTF8.self)
            XCTAssertFalse(text.contains(suggestion))
            XCTAssertFalse(text.contains("guidance"))
            XCTAssertFalse(text.contains("private"))
        }
    }

    func testDraftDoesNotExposeInvalidInputsOrTouchFarm() throws {
        let farm = Farm.fresh(in: FileManager.default.temporaryDirectory)
        let host = FarmInstance(farm)
        host.farm.bind = "private-address"
        host.farm.port = "private-port"
        host.problem = "private-error"
        let row = try object(Diagnostics(host: host, activeHosts: 0))
        XCTAssertEqual(row["configuredNetwork"] as? String, "invalid")
        XCTAssertEqual(row["configuredPort"] as? String, "invalid")
        XCTAssertEqual(row["problem"] as? String, "configuration")
        XCTAssertNil(row["live"])
        XCTAssertFalse(FileManager.default.fileExists(atPath: farm.directory.path))
    }

    func testExportMatchesPreviewAndNeverOverwrites() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: folder) }
        let host = FarmInstance(Farm.fresh())
        let export = try DiagnosticExport(Diagnostics(host: host, activeHosts: 0))
        let report = export.data
        let output = try export.write(in: folder)
        XCTAssertEqual(try Data(contentsOf: output), report)
        XCTAssertEqual(output.lastPathComponent, "ValleyManager-Diagnostics.json")
        let existing = Data("keep".utf8)
        try existing.write(to: output)
        let next = try export.write(in: folder)
        XCTAssertNotEqual(output, next)
        XCTAssertEqual(try Data(contentsOf: output), existing)
        XCTAssertEqual(try Data(contentsOf: next), report)
        try existing.write(to: folder.appendingPathComponent("current.json"))
        XCTAssertThrowsError(try export.write(in: folder))
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: folder.path).count, 3)
    }

func testOnlyLiveAndValidCountsAreExported() throws {
        let status = try JSONDecoder().decode(ServerStatus.self, from: Data(ready.dropFirst(8).utf8))
        XCTAssertFalse(try XCTUnwrap(Diagnostics.Live(status, manualRevision: 23)).unsavedChanges)
        let malformed = ready.replacingOccurrences(of: #""online":1"#, with: #""online":987654"#)
        let bad = try JSONDecoder().decode(ServerStatus.self, from: Data(malformed.dropFirst(8).utf8))
        XCTAssertNil(Diagnostics.Live(bad, manualRevision: nil))
        XCTAssertNil(Diagnostics.Live(nil, manualRevision: nil))
    }

    func testSelectedFarmOnlyAndConfirmedShutdown() async throws {
        let domain = "valley.diagnostics.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: domain))
        defer { defaults.removePersistentDomain(forName: domain) }
        let session = FarmSession(history: FarmHistory(defaults: defaults))
        let host = session.selected
        host.farm.name = "private-farm"
        host.farm.port = "24642"
        host.farm.autosave = "0"
        let saved = #"@valley {"v":1,"event":"saved","revision":23,"saveId":"94d3e529-da3c-470e-a2d5-0b796aa4ad16"}"#
        let script = "echo '\(ready)'; sleep 1; echo '\(saved)'"
        host.server.start(executable: URL(fileURLWithPath: "/bin/sh"), arguments: ["-c", script])
        defer { host.server.stop() }
        try await wait(host, .running)
        session.previewDiagnostics()
        let initial = try XCTUnwrap(session.diagnostics?.data)
        session.newFarm()
        session.farm.name = "private-draft"
        XCTAssertEqual(session.diagnostics?.data, initial)
        session.previewDiagnostics()
        let draft = try XCTUnwrap(session.diagnostics?.data)
        XCTAssertFalse(String(decoding: draft, as: UTF8.self).contains("private"))
        let row = try XCTUnwrap(JSONSerialization.jsonObject(with: draft) as? [String: Any])
        XCTAssertEqual(row["activeHosts"] as? Int, 1)
        XCTAssertEqual(row["state"] as? String, "idle")
        XCTAssertNil(row["live"])
        try await wait(host, .stopped)
        let stopped = try object(Diagnostics(host: host, activeHosts: 0))
        XCTAssertEqual(stopped["finalSaveConfirmed"] as? Bool, true)
        XCTAssertEqual(stopped["autoSaveEnabled"] as? Bool, false)
        XCTAssertEqual(stopped["configuredPort"] as? String, "standard")
        XCTAssertEqual(stopped["configuredNetwork"] as? String, "loopback")
        XCTAssertNil(stopped["live"])
    }

    func testSymlinkDoesNotRedirectWriteAndLockProtectsNewFarm() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let files = FileManager.default
        try files.createDirectory(at: folder, withIntermediateDirectories: false)
        defer { try? files.removeItem(at: folder) }
        let victim = folder.appendingPathComponent("private.json")
        let link = folder.appendingPathComponent("ValleyManager-Diagnostics.json")
        let original = Data("keep".utf8)
        try original.write(to: victim)
        try files.createSymbolicLink(at: link, withDestinationURL: victim)
        let host = FarmInstance(Farm.fresh())
        let export = try DiagnosticExport(Diagnostics(host: host, activeHosts: 0))
        let file = try export.write(in: folder)
        XCTAssertNotEqual(file, link)
        XCTAssertEqual(try Data(contentsOf: victim), original)
        try original.write(to: folder.appendingPathComponent(".lan.lock"))
        XCTAssertThrowsError(try export.write(in: folder))
        XCTAssertThrowsError(try export.write(in: victim))
    }
}
