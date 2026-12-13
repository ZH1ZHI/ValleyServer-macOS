import Foundation
import XCTest
@testable import ValleyManager

final class FarmDirectoryTests: XCTestCase {
    private let files = FileManager.default
    private var root: URL!

    override func setUpWithError() throws {
        root = files.temporaryDirectory.appendingPathComponent("农场 \(UUID())", isDirectory: true)
        try files.createDirectory(at: root, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try files.removeItem(at: root)
    }

    func testCanonicalPathsIncludeMissingChildrenAndRejectAliasesWithoutCreatingFiles() throws {
        let alias = root.appendingPathComponent("shortcut", isDirectory: true)
        try files.createSymbolicLink(at: alias, withDestinationURL: root)
        let child = root.appendingPathComponent("新 农场/一", isDirectory: true)
        let draft = alias.appendingPathComponent("新 农场/一", isDirectory: true)
        let resolved = try FarmDirectory.validate(draft, active: [])
        XCTAssertTrue(resolved.path.hasPrefix("/"))
        XCTAssertEqual(resolved.path, root.resolvingSymlinksInPath().appendingPathComponent("新 农场/一").path)
        XCTAssertThrowsError(try FarmDirectory.validate(child, active: [draft]))
        XCTAssertThrowsError(try FarmDirectory.validate(alias, active: [root]))
        XCTAssertThrowsError(try FarmDirectory.validate(root, active: [root]))
        XCTAssertNoThrow(try FarmDirectory.validate(root.appendingPathComponent("另一座"), active: [draft]))
        XCTAssertEqual(try files.contentsOfDirectory(atPath: root.path), ["shortcut"])
    }

    func testPendingNamesRespectVolumeCaseSensitivity() throws {
        let first = root.appendingPathComponent("Garden")
        let second = root.appendingPathComponent("garden")
        let caseSensitive = try root.resourceValues(forKeys: [.volumeSupportsCaseSensitiveNamesKey])
            .volumeSupportsCaseSensitiveNames
        if caseSensitive == false {
            XCTAssertThrowsError(try FarmDirectory.validate(second, active: [first]))
        } else {
            XCTAssertNoThrow(try FarmDirectory.validate(second, active: [first]))
        }
    }

    func testRejectsInvalidDirectoriesAndUnsafeLockFiles() throws {
        let file = root.appendingPathComponent("notes")
        try Data().write(to: file)
        let broken = root.appendingPathComponent("missing")
        try files.createSymbolicLink(at: broken, withDestinationURL: root.appendingPathComponent("nowhere"))
        for invalid in [file, file.appendingPathComponent("sub"), broken,
                        URL(string: "file://remote.invalid/share")!, URL(string: "https://example.invalid")!,
                        URL(string: "file:relative")!] {
            XCTAssertThrowsError(try FarmDirectory.validate(invalid, active: []), invalid.absoluteString)
        }
        let lock = root.appendingPathComponent(".lan.lock")
        try files.createSymbolicLink(at: lock, withDestinationURL: file)
        XCTAssertThrowsError(try FarmDirectory.validate(root, active: []))
        XCTAssertTrue(try Data(contentsOf: file).isEmpty)
        try files.removeItem(at: lock)
        try files.createDirectory(at: lock, withIntermediateDirectories: false)
        XCTAssertThrowsError(try FarmDirectory.validate(root, active: []))
        try files.removeItem(at: lock)
        XCTAssertEqual(mkfifo(lock.path, 0o600), 0)
        XCTAssertThrowsError(try FarmDirectory.validate(root, active: []))
    }

    @MainActor
    func testIndependentHostHoldsExclusiveLockOnlyWhileRunning() async throws {
        guard let executable = ProcessInfo.processInfo.environment["VALLEY_SERVER_EXECUTABLE"] else {
            throw XCTSkip("A published LAN executable is required.")
        }
        let host = ServerController()
        let lock = root.appendingPathComponent(".lan.lock")
        XCTAssertNoThrow(try FarmDirectory.validate(root, active: []))
        XCTAssertFalse(files.fileExists(atPath: lock.path))
        host.start(executable: URL(fileURLWithPath: executable),
                   arguments: ["--data", root.path, "--bind", "127.0.0.1", "--port", String(try FarmPort.suggest(bind: "127.0.0.1"))])
        let deadline = ContinuousClock.now + .seconds(20)
        while host.state == .starting && ContinuousClock.now < deadline {
            try await Task.sleep(for: .milliseconds(20))
        }
        XCTAssertEqual(host.state, .running, host.errorMessage ?? "")
        XCTAssertThrowsError(try FarmDirectory.validate(root, active: [])) { error in
            XCTAssertTrue(error.localizedDescription.contains("占用"))
        }
        host.stop()
        let stopDeadline = ContinuousClock.now + .seconds(15)
        while host.isActive && ContinuousClock.now < stopDeadline {
            try await Task.sleep(for: .milliseconds(20))
        }
        XCTAssertEqual(host.state, .stopped)
        XCTAssertTrue(files.fileExists(atPath: lock.path))
        XCTAssertNoThrow(try FarmDirectory.validate(root, active: []))
        XCTAssertTrue(files.fileExists(atPath: lock.path))
    }
}
