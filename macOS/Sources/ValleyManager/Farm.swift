import Darwin
import Foundation

struct Farm: Codable, Hashable {
    var name = "我的农场"
    var directory: URL
    var existing = false
    var bind = "127.0.0.1"
    var port = "24642"
    var autosave = "60"
    static let playerRange = 1...8
    var players = 4
    var separate = false
    var practice = false
    var lastSeason: Int?

    static let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("ValleyServer/Farms", isDirectory: true)

    static func fresh(in root: URL = base) -> Farm {
        Farm(directory: root.appendingPathComponent("Farm-" + UUID().uuidString.prefix(12), isDirectory: true))
    }

    var hasManifest: Bool {
        FileManager.default.fileExists(atPath: directory.appendingPathComponent("current.json").path)
    }

    struct Problem: LocalizedError {
        let errorDescription: String?
        init(_ reason: String) { errorDescription = reason }
    }

    var udpPort: Int {
        get throws {
            guard let number = Int(port), (1...65535).contains(number) else {
                throw Problem("UDP 端口应在 1 至 65535 之间。")
            }
            return number
        }
    }

    func arguments(interfaces: [String]) throws -> [String] {
        guard directory.isFileURL, directory.path.hasPrefix("/") else {
            throw Problem("存档目录必须是本机的绝对路径。")
        }
        guard !name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            throw Problem("请填写农场显示名称。")
        }
        guard bind == "127.0.0.1" || (interfaces.contains(bind) && Self.isPrivate(bind)) else {
            throw Problem("所选局域网地址不可用，请刷新网卡或切换到仅本机。")
        }
        let number = try udpPort
        guard let seconds = Int(autosave), (0...86400).contains(seconds) else {
            throw Problem("自动保存检查间隔应在 0 至 86400 秒之间。")
        }
        var args = ["--data", directory.path, "--bind", bind, "--port", String(number),
                    "--autosave-seconds", String(seconds)]
        if existing {
            guard hasManifest else { throw Problem("找不到 current.json。请重新选择存档目录或从备份恢复。") }
        } else {
            if FileManager.default.fileExists(atPath: directory.path) {
                let files = try FileManager.default.contentsOfDirectory(atPath: directory.path)
                guard files.allSatisfy({ $0 == ".DS_Store" || $0 == ".lan.lock" }) else {
                    throw Problem("新农场需要空目录。已有存档请用「打开农场」。")
                }
            }
            guard Self.playerRange.contains(players) else { throw Problem("请选择 1 至 8 个角色位。") }
            args += ["--new-players", String(players), "--new-wallet", separate ? "separate" : "shared"]
            if practice { args.append("--new-scenes") }
        }
        return args
    }

    static func command(executable: URL, arguments: [String]) -> String {
        ([executable.path] + arguments).map {
            "'" + $0.replacingOccurrences(of: "'", with: "'\\''") + "'"
        }.joined(separator: " ")
    }

    static func isPrivate(_ value: String) -> Bool {
        var address = in_addr()
        guard inet_pton(AF_INET, value, &address) == 1 else { return false }
        let n = UInt32(bigEndian: address.s_addr)
        return n >> 24 == 10 || n >> 20 == 0xac1 || n >> 16 == 0xc0a8
    }

    static func interfaces() -> [String] {
        var first: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&first) == 0, let head = first else { return [] }
        defer { freeifaddrs(head) }
        var addresses = Set<String>()
        for entry in sequence(first: head, next: { $0.pointee.ifa_next }) {
            guard let address = entry.pointee.ifa_addr, Int32(address.pointee.sa_family) == AF_INET,
                  entry.pointee.ifa_flags & UInt32(IFF_UP) != 0 else { continue }
            var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
            guard getnameinfo(address, socklen_t(address.pointee.sa_len), &host, socklen_t(host.count),
                              nil, 0, NI_NUMERICHOST) == 0 else { continue }
            let value = String(cString: host)
            if isPrivate(value) { addresses.insert(value) }
        }
        return addresses.sorted()
    }
}

struct FarmHistory {
    private let defaults: UserDefaults
    private let key = "valley.recent.v1"
    private(set) var items: [Farm]

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        items = defaults.data(forKey: key).flatMap { try? JSONDecoder().decode([Farm].self, from: $0) } ?? []
    }

    mutating func remember(_ farm: inout Farm) {
        guard farm.hasManifest else { return }
        farm.existing = true
        items.removeAll { $0.directory.standardizedFileURL.path == farm.directory.standardizedFileURL.path }
        items = [farm] + items.prefix(9)
        defaults.set(try? JSONEncoder().encode(items), forKey: key)
    }
}
