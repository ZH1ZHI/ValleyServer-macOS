import Foundation
import XCTest
@testable import ValleyManager

final class FarmTests: XCTestCase {
    private var root: URL!
    override func setUpWithError() throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("测试 档 '$(whoami) " + UUID().uuidString)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    }
    override func tearDownWithError() throws { try FileManager.default.removeItem(at: root) }

    func testNewWorldIsLocalByDefaultWithIndependentPath() throws {
        let first = Farm.fresh(in: root)
        XCTAssertNotEqual(first.directory, Farm.fresh(in: root).directory)
        XCTAssertEqual(try first.arguments(interfaces: []), [
            "--data", first.directory.path, "--bind", "127.0.0.1", "--port", "24642",
            "--autosave-seconds", "60", "--new-players", "4", "--new-wallet", "shared"
        ])
        XCTAssertFalse(FileManager.default.fileExists(atPath: first.directory.path))
    }

    func testCapacityRangeMatchesLANHost() throws {
        var farm = Farm.fresh(in: root)
        for count in 0...9 {
            farm.players = count
            if (1...8).contains(count) {
                let arguments = try farm.arguments(interfaces: [])
                let flag = try XCTUnwrap(arguments.firstIndex(of: "--new-players"))
                XCTAssertEqual(arguments[flag + 1], String(count))
            } else {
                XCTAssertThrowsError(try farm.arguments(interfaces: []))
            }
        }
    }

    func testCollisionAfterWorldCreationRequiresExplicitResumeWithoutCreationFlags() throws {
        var farm = Farm.fresh(in: root)
        farm.directory = root
        farm.practice = true
        farm.players = 4
        farm.separate = true
        XCTAssertTrue(try farm.arguments(interfaces: []).contains("--new-scenes"))
        try Data("{}".utf8).write(to: root.appendingPathComponent("current.json"))
        XCTAssertThrowsError(try farm.arguments(interfaces: []))
        farm.existing = true
        let args = try farm.arguments(interfaces: [])
        XCTAssertFalse(args.contains { $0.hasPrefix("--new-") })
        XCTAssertEqual(args.dropFirst().first, root.path)
        try FileManager.default.removeItem(at: root.appendingPathComponent("current.json"))
        XCTAssertThrowsError(try farm.arguments(interfaces: []), "Missing farm must not create a replacement")
    }

    func testNewFolderWithOrphanedDataIsNotReused() throws {
        var farm = Farm.fresh(in: root)
        farm.directory = root
        try Data().write(to: root.appendingPathComponent("snapshot-backup.json"))
        XCTAssertThrowsError(try farm.arguments(interfaces: []))
    }

    func testRejectsOfflineOrPublicAddressesAndOutOfRangeNumbers() throws {
        var farm = Farm.fresh(in: root)
        farm.bind = "10.20.30.40"
        XCTAssertThrowsError(try farm.arguments(interfaces: []))
        XCTAssertTrue(try farm.arguments(interfaces: [farm.bind]).contains(farm.bind))
        for address in ["0.0.0.0", "192.169.1.1", "172.32.0.1", "10.0.0.256"] {
            farm.bind = address
            XCTAssertThrowsError(try farm.arguments(interfaces: [address]))
        }
        farm.bind = "127.0.0.1"
        farm.port = "65536"
        XCTAssertThrowsError(try farm.arguments(interfaces: []))
        farm.port = "24642"
        farm.autosave = "-1"
        XCTAssertThrowsError(try farm.arguments(interfaces: []))
    }

    func testCopiedCommandPreservesSpacesAndQuotesWithoutShellExpansion() throws {
        let farm = Farm.fresh(in: root)
        let args = try farm.arguments(interfaces: [])
        let script = Farm.command(executable: URL(fileURLWithPath: "/usr/bin/printf"), arguments: ["%s\\n"] + args)
        let shell = Process()
        let output = Pipe()
        shell.executableURL = URL(fileURLWithPath: "/bin/sh")
        shell.arguments = ["-c", script]
        shell.standardOutput = output
        try shell.run()
        shell.waitUntilExit()
        XCTAssertEqual(shell.terminationStatus, 0)
        XCTAssertEqual(String(decoding: output.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self),
                       args.joined(separator: "\n") + "\n")
    }
}

final class HistoryTests: XCTestCase {
    func testRecordOnlyCreatedFarmsAndRememberExistingPathAfterFailure() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let suite = "test.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        var library = FarmHistory(defaults: defaults)
        var draft = Farm(name: "山谷", directory: folder)
        library.remember(&draft)
        XCTAssertFalse(draft.existing)
        XCTAssertTrue(library.items.isEmpty)
        try Data("{}".utf8).write(to: folder.appendingPathComponent("current.json"))
        library.remember(&draft)
        XCTAssertTrue(draft.existing)
        draft.port = "24645"
        library.remember(&draft)
        let restored = FarmHistory(defaults: defaults).items
        XCTAssertEqual(restored.count, 1)
        XCTAssertEqual(restored.first?.port, "24645")
        XCTAssertEqual(restored.first?.name, "山谷")
        XCTAssertEqual(restored.first?.existing, true)
    }
}
