import Foundation

/// An allowlist, never a serialization of Farm, ServerStatus, logs or error messages.
struct Diagnostics: Encodable {
    enum Network: String, Encodable { case loopback, lan, invalid }
    enum Port: String, Encodable { case standard, custom, invalid }
    enum Problem: String, Encodable {
        case configuration, startupFailed, unexpectedExit, heartbeatTimeout, manualSaveFailed
    }

    struct Live: Encodable {
        enum Phase: String, Encodable { case running, transitionPending, unknown }
        let phase: Phase
        let online, capacity: Int
        let saving, unsavedChanges: Bool

        init?(_ status: ServerStatus?, manualRevision: Int?) {
            guard let status, Farm.playerRange.contains(status.maxPlayers),
                  (0...status.maxPlayers).contains(status.online) else { return nil }
            phase = Phase(rawValue: status.phase) ?? .unknown
            online = status.online
            capacity = status.maxPlayers
            saving = status.saving
            unsavedChanges = status.revision > max(status.savedRevision, manualRevision ?? 0)
        }
    }

    let schema = 1
    let managerVersion: String
    let macOS: String
    let protocolVersion = ServerStatus.supportedProtocol
    let activeHosts: Int
    let state: ServerState
    let configuredNetwork: Network
    let configuredPort: Port
    let autoSaveEnabled: Bool?
    let live: Live?
    let manualSavePending, finalSaveConfirmed: Bool
    let problem: Problem?

    @MainActor
    init(host: FarmInstance, activeHosts: Int) {
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String
        if let version, version.range(of: #"^[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}\z"#, options: .regularExpression) != nil {
            managerVersion = version
        } else { managerVersion = "development" }
        let os = ProcessInfo.processInfo.operatingSystemVersion
        macOS = "\(os.majorVersion).\(os.minorVersion)"
        self.activeHosts = activeHosts
        let farm = host.farm
        let server = host.server
        state = server.state
        configuredNetwork = farm.bind == "127.0.0.1" ? .loopback : Farm.isPrivate(farm.bind) ? .lan : .invalid
        if let port = try? farm.udpPort {
            configuredPort = port == 24642 ? .standard : .custom
        } else { configuredPort = .invalid }
        autoSaveEnabled = Int(farm.autosave).flatMap { (0...86400).contains($0) ? $0 > 0 : nil }
        live = Live(host.live, manualRevision: server.manualRevision)
        manualSavePending = server.pendingSave != nil
        finalSaveConfirmed = state == .stopped && server.finalRevision != nil
        if state == .unresponsive { problem = .heartbeatTimeout }
        else if state == .failed { problem = server.status == nil ? .startupFailed : .unexpectedExit }
        else if server.manualError != nil { problem = .manualSaveFailed }
        else if host.problem != nil { problem = .configuration }
        else { problem = nil }
    }

    // Local guidance uses only the same typed snapshot shown in the preview.
    // A computed property is never included in the schema-1 JSON.
    var guidance: String? {
        switch problem {
        case .heartbeatTimeout:
            return "服务端暂未响应。先检查最近日志和保存状态，避免强制退出或同时启动第二个进程。"
        case .manualSaveFailed:
            return "手动保存未确认。请检查磁盘空间和存档目录的写入权限，重试并等待保存回执后再停服。"
        case .unexpectedExit:
            return "服务端意外退出。确认进程已结束后，先备份整个存档目录，再检查最近日志和最后一次保存。"
        case .startupFailed:
            return "启动失败。请检查应用是否完整解压、端口是否可用，以及存档目录是否已由其他进程使用。"
        case .configuration where configuredNetwork == .invalid:
            return "监听地址无效。请选择本机或当前局域网接口的地址。"
        case .configuration where configuredPort == .invalid:
            return "端口无效。请在农场设置中选择「查找空闲端口」。"
        case .configuration where autoSaveEnabled == nil:
            return "自动保存间隔无效。请输入 0 到 86400 之间的整数秒，0 表示关闭自动保存。"
        case .configuration:
            return "请按农场设置中的提示检查配置，并确认同一存档和端口未被其他进程使用。"
        case nil:
            return nil
        }
    }

    func encoded() throws -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        return try encoder.encode(self)
    }
}

/// Keep one immutable snapshot from opening the preview to saving the file.
/// The sheet identity is local to SwiftUI and is never encoded.
struct DiagnosticExport: Identifiable {
    let id = UUID()
    let data: Data
    let guidance: String?

    init(_ snapshot: Diagnostics) throws {
        data = try snapshot.encoded()
        guidance = snapshot.guidance
    }

    func write(in directory: URL) throws -> URL {
        guard directory.isFileURL, !["current.json", ".lan.lock"].contains(where: {
            FileManager.default.fileExists(atPath: directory.appendingPathComponent($0).path)
        }) else { throw CocoaError(.fileWriteNoPermission) }

        for number in 1...100 {
            let suffix = number == 1 ? "" : "-\(number)"
            let file = directory.appendingPathComponent("ValleyManager-Diagnostics\(suffix).json")
            do {
                try data.write(to: file, options: .withoutOverwriting)
                return file
            } catch CocoaError.fileWriteFileExists { continue }
        }
        throw CocoaError(.fileWriteFileExists)
    }
}
