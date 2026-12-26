import CryptoKit
import Darwin
import Foundation

enum FarmArchive {
    enum Mode { case backup, restore }
    struct Fallback: Error { let digest: String }

    static var backups: URL {
        Farm.base.deletingLastPathComponent().appendingPathComponent("Backups", isDirectory: true)
    }

    private struct Entry: Codable {
        let File: String
        let Sha256: String

        func matches(in folder: URL) -> Bool {
            guard File.hasPrefix("snapshot-"), File.hasSuffix(".json"),
                  !File.contains("/"), !File.contains("\0"), Sha256.count == 64 else { return false }
            let file = folder.appendingPathComponent(File)
            var info = stat()
            guard lstat(file.path, &info) == 0, info.st_mode & S_IFMT == S_IFREG,
                  let data = try? Data(contentsOf: file, options: .mappedIfSafe) else { return false }
            return SHA256.hash(data: data).map { String(format: "%02X", $0) }.joined() == Sha256
        }
    }

    private struct Manifest: Codable {
        let Current: Entry
        let Previous: Entry?
        var Automatic: Bool? = nil
    }

    static func usage(_ source: URL) throws -> Int64 {
        try walk(source, destination: nil)
    }

    // Sum logical file sizes. Skip neither hidden entries nor nested folders, and
    // never follow a symlink, copy a device or open a FIFO as a snapshot.
    private static func walk(_ source: URL, destination: URL?) throws -> Int64 {
        let fm = FileManager.default
        var bytes: Int64 = 0
        for file in try fm.contentsOfDirectory(at: source, includingPropertiesForKeys: nil) {
            let target = destination?.appendingPathComponent(file.lastPathComponent)
            var info = stat()
            guard lstat(file.path, &info) == 0 else { throw Farm.Problem("目录内容已变化，请重试。") }
            switch info.st_mode & S_IFMT {
            case S_IFDIR:
                if let target { try fm.createDirectory(at: target, withIntermediateDirectories: false) }
                bytes += try walk(file, destination: target)
            case S_IFREG:
                bytes += info.st_size
                if let target { try fm.copyItem(at: file, to: target) }
            default:
                throw Farm.Problem("目录中包含链接或特殊文件，无法安全复制。")
            }
        }
        return bytes
    }

    // Use the same model validation as the host. --farm-report rejects any
    // automatic fallback, opens no network port and never mutates the world.
    private static func validModel(_ folder: URL, verifier: URL) throws -> Bool {
        let check = Process()
        check.executableURL = verifier
        check.arguments = ["--farm-report", "--data", folder.path]
        check.standardOutput = FileHandle.nullDevice
        check.standardError = FileHandle.nullDevice
        check.standardInput = FileHandle.nullDevice
        try check.run()
        check.waitUntilExit()
        return check.terminationReason == .exit && check.terminationStatus == 0
    }

    static func copy(_ source: URL, into root: URL, mode: Mode, verifier: URL,
                     approvedPrevious: String? = nil, name: String = "") throws -> URL {
        let fm = FileManager.default
        let path = try FarmDirectory.validate(source, active: [])
        let parent = try FarmDirectory.validate(root, active: [])
        let from = path.path.lowercased()
        guard from != "/", parent.path.lowercased() != from,
              !parent.path.lowercased().hasPrefix(from + "/") else {
            throw Farm.Problem("备份和恢复目录不能位于原存档内。")
        }
        let lock = path.appendingPathComponent(".lan.lock")
        let fd = open(lock.path, O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC)
        defer { if fd >= 0 { close(fd) } }
        if fd >= 0 {
            guard flock(fd, LOCK_SH | LOCK_NB) == 0 else { throw Farm.Problem("请先安全停止该农场。") }
        } else if errno != ENOENT {
            throw Farm.Problem("无法读取目录锁。")
        }
        let pointer = path.appendingPathComponent("current.json")
        var info = stat()
        guard lstat(pointer.path, &info) == 0, info.st_mode & S_IFMT == S_IFREG,
              info.st_size <= 1_048_576, let bytes = try? Data(contentsOf: pointer),
              let manifest = try? JSONDecoder().decode(Manifest.self, from: bytes) else {
            throw Farm.Problem("缺少有效的 current.json 清单，请选择完整的独立服备份。")
        }
        try fm.createDirectory(at: parent, withIntermediateDirectories: true)
        let id = UUID().uuidString
        let stage = parent.appendingPathComponent(".partial-\(id)", isDirectory: true)
        try fm.createDirectory(at: stage, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        defer { try? fm.removeItem(at: stage) }
        _ = try walk(path, destination: stage)
        let stagedPointer = stage.appendingPathComponent("current.json")
        guard try Data(contentsOf: stagedPointer) == bytes, try Data(contentsOf: pointer) == bytes,
              fd >= 0 || !fm.fileExists(atPath: lock.path) else {
            throw Farm.Problem("复制期间存档发生变化，请停服后重试。")
        }

        if try !manifest.Current.matches(in: stage) || !validModel(stage, verifier: verifier) {
            guard mode == .restore else {
                throw Farm.Problem("当前快照校验失败。可用「从备份恢复」检查是否能从上一代生成新档。")
            }
            guard let previous = manifest.Previous, previous.matches(in: stage) else {
                throw Farm.Problem("当前快照损坏，且没有通过摘要校验的上一代。原目录未改动。")
            }
            // Promote only in the unpublished copy. Never fix up the user's source.
            let repaired = Manifest(Current: previous, Previous: nil)
            try JSONEncoder().encode(repaired).write(to: stagedPointer, options: .atomic)
            guard try validModel(stage, verifier: verifier) else {
                throw Farm.Problem("两代快照均不可用。请改选其他备份。")
            }
            guard approvedPrevious == previous.Sha256 else { throw Fallback(digest: previous.Sha256) }
        } else if mode == .restore && manifest.Automatic == true {
            // A restored copy is a new live farm. Never import the archive's
            // read-only flag or deletion history, or edit the original backup.
            guard manifest.Previous?.matches(in: stage) != false else {
                throw Farm.Problem("上一代自动备份损坏。请先保留原档，再单独恢复当前代。")
            }
            let fresh = Manifest(Current: manifest.Current, Previous: manifest.Previous)
            try JSONEncoder().encode(fresh).write(to: stagedPointer, options: .atomic)
            guard try validModel(stage, verifier: verifier) else {
                throw Farm.Problem("恢复副本校验失败，原备份未改动。")
            }
        }
        let tag = String(name.unicodeScalars.filter { CharacterSet.alphanumerics.contains($0) }.prefix(20).map(Character.init))
        let date = Date().ISO8601Format().replacingOccurrences(of: ":", with: "")
        let title = mode == .backup ? "Backup-\(tag)-\(date)" : "Restored"
        let target = parent.appendingPathComponent("\(title)-\(id.prefix(12))", isDirectory: true)
        guard renamex_np(stage.path, target.path, UInt32(RENAME_EXCL)) == 0 else {
            throw Farm.Problem("无法创建新目录，请检查空间和访问权限。")
        }
        return target
    }
}
