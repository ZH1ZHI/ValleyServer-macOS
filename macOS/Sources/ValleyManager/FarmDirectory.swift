import Darwin
import Foundation

enum FarmDirectory {
    static func validate(_ directory: URL, active: [URL]) throws -> URL {
        let (path, ancestor) = try canonical(directory)
        for other in active {
            let (peer, _) = try canonical(other)
            if sameDirectory(path, peer, under: ancestor) {
                throw Farm.Problem("该存档目录已被运行中的农场占用，请先安全停服或选择其他目录。")
            }
        }
        try checkLock(path.appendingPathComponent(".lan.lock"))
        return path
    }

    private static func sameDirectory(_ a: URL, _ b: URL, under ancestor: URL) -> Bool {
        if a.path == b.path { return true }
        var first = stat(), second = stat()
        if lstat(a.path, &first) == 0 && lstat(b.path, &second) == 0 {
            return first.st_dev == second.st_dev && first.st_ino == second.st_ino
        }
        guard a.path.caseInsensitiveCompare(b.path) == .orderedSame else { return false }
        let volume = try? ancestor.resourceValues(forKeys: [.volumeSupportsCaseSensitiveNamesKey])
        return volume?.volumeSupportsCaseSensitiveNames == false
    }

    // New farms can have several missing parents. Resolve the deepest existing
    // ancestor so that two drafts reached through different symlinks still match.
    private static func canonical(_ directory: URL) throws -> (path: URL, ancestor: URL) {
        let invalid = Farm.Problem("请选择有效的本机存档目录。")
        guard directory.isFileURL, ["", "localhost"].contains(directory.host ?? ""),
              directory.relativePath.hasPrefix("/"), !directory.path.contains("\0"),
              directory.query == nil, directory.fragment == nil else { throw invalid }
        var parent = directory
        var missing = [String]()
        var info = stat()
        while lstat(parent.path, &info) != 0 {
            guard errno == ENOENT, parent.path != "/", !parent.lastPathComponent.isEmpty else { throw invalid }
            guard ![".", ".."].contains(parent.lastPathComponent) else { throw invalid }
            missing.append(parent.lastPathComponent)
            parent.deleteLastPathComponent()
        }
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: parent.path, isDirectory: &isDirectory),
              isDirectory.boolValue else { throw invalid }
        let ancestor = parent.resolvingSymlinksInPath()
        let path = missing.reversed().reduce(ancestor) { $0.appendingPathComponent($1, isDirectory: true) }
        return (path, ancestor)
    }

    // The host holds FileShare.None for its lifetime. The file remains after
    // shutdown. Probe without creating or deleting it and release before launch.
    private static func checkLock(_ lock: URL) throws {
        let invalid = Farm.Problem("无法检查存档目录的 .lan.lock，请检查文件类型和访问权限。")
        var info = stat()
        guard lstat(lock.path, &info) == 0 else {
            if errno == ENOENT { return }
            throw invalid
        }
        guard info.st_mode & S_IFMT == S_IFREG else { throw invalid }
        let fd = open(lock.path, O_RDONLY | O_NOFOLLOW | O_CLOEXEC | O_NONBLOCK)
        guard fd >= 0 else { throw invalid }
        defer { close(fd) }
        guard fstat(fd, &info) == 0, info.st_mode & S_IFMT == S_IFREG else { throw invalid }
        guard flock(fd, LOCK_SH | LOCK_NB) == 0 else {
            if errno == EWOULDBLOCK {
                throw Farm.Problem("该存档目录已被其他进程占用。请先安全停服，勿删除 .lan.lock。")
            }
            throw invalid
        }
    }
}
