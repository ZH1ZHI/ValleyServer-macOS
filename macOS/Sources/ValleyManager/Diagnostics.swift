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
