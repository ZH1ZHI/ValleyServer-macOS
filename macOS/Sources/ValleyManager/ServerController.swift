import Combine
import Darwin
import Foundation

enum ServerState: String, Encodable {
    case idle, starting, running, stopping, unresponsive, stopped, failed
}

struct PlayerStatus: Decodable, Equatable {
    let slot: Int
    let name: String
    let online: Bool
    let location: String?
    let gold: Int?
}

struct ServerStatus: Decodable, Equatable {
    static let supportedProtocol = "1.6.15"
    let worldId, bind, data, wallet, phase: String
    let port, online, maxPlayers, revision, savedRevision: Int
    let year, season, day, time: Int
    let saving, practice: Bool

    // Older v1 hosts do not advertise the live dashboard fields.
    let weather, forecast: String?
    let luck: Double?
    let sharedGold: Int?
    let players: [PlayerStatus]?
}

private struct HostEvent: Decodable {
    let v: Int
    let event: String
    let revision: Int?
    let saveId, message: String?
    let requestId: UUID?
}

/// Owns only the child it launched. A timed-out server is still an owned process.
@MainActor
final class ServerController: ObservableObject {
    @Published private(set) var state: ServerState = .idle
    @Published private(set) var status: ServerStatus?
    @Published private(set) var logs: [String] = []
    @Published private(set) var errorMessage: String?
    @Published private(set) var finalRevision: Int?
    @Published private(set) var savedAt: Date?
    @Published private(set) var pendingSave: UUID?
    @Published private(set) var manualRevision: Int?
    @Published private(set) var manualError: String?
    private var commands: FileHandle?
    private var saveTimer: Task<Void, Never>?
    var canSave: Bool {
        state == .running && status?.phase == "running" && status?.saving == false
            && pendingSave == nil && commands != nil
    }
    var isActive: Bool { child != nil }

    private var child: Process?
    private var receipt: Int?
    private var highestRevision = 0
    private var requestedRevision = 0
    private var stopRequested = false
    private var watchdog: Task<Void, Never>?
    private let timeout: TimeInterval

    init(timeout: TimeInterval = 15) {
        self.timeout = timeout
    }

    func clearOfflineStatus() {
        guard !isActive else { return }
        status = nil
        finalRevision = nil
        savedAt = nil
        manualRevision = nil
        manualError = nil
        errorMessage = nil
        state = .idle
    }

    func start(executable: URL, arguments: [String]) {
        guard child == nil else { return }
        let process = Process()
        let output = Pipe(), errors = Pipe()
        process.executableURL = executable
        process.arguments = arguments + ["--status-json"]
        if arguments.contains("--manager-input") {
            let input = Pipe()
            process.standardInput = input
            let writer = input.fileHandleForWriting
            if fcntl(writer.fileDescriptor, F_SETNOSIGPIPE, 1) != -1 {
                commands = writer
            } else {
                try? writer.close()
            }
        } else {
            process.standardInput = FileHandle.nullDevice
        }
        manualError = nil
        manualRevision = nil
        process.standardOutput = output
        process.standardError = errors

        child = process
        status = nil
        receipt = nil
        highestRevision = 0
        finalRevision = nil
        savedAt = nil
        errorMessage = nil
        logs = []
        stopRequested = false
        state = .starting
        do {
            try process.run()
        } catch {
            child = nil
            closeInput()
            errorMessage = error.localizedDescription
            state = .failed
            return
        }
        armWatchdog()

        // Drain both pipes before publishing the exit result. The last receipt can
        // still be buffered after the child has exited. Only stdout carries events.
        let readers = DispatchGroup()
        let queue = DispatchQueue.global(qos: .utility)
        for pipe in [output, errors] {
            let structured = pipe === output
            queue.async(group: readers) { [weak self] in
                Self.readLines(pipe.fileHandleForReading) { line in
                    DispatchQueue.main.async { [weak self] in
                        self?.receive(line, structured: structured)
                    }
                }
            }
        }
        readers.notify(queue: queue) { [weak self] in
            process.waitUntilExit()
            let normal = process.terminationReason == .exit && process.terminationStatus == 0
            DispatchQueue.main.async {
                self?.finished(normal: normal)
            }
        }
    }

    func saveNow() {
        guard canSave, let commands else { return }
        let request = UUID()
        manualRevision = nil
        manualError = nil
        // A heartbeat can advance the world while this save is in flight.
        requestedRevision = highestRevision
        pendingSave = request
        do {
            try commands.write(contentsOf: Data("save \(request.uuidString)\n".utf8))
        } catch {
            pendingSave = nil
            manualError = "未能发送保存请求，请检查服务端状态。"
            return
        }
        saveTimer = Task { [weak self, timeout] in
            try? await Task.sleep(for: .seconds(timeout))
            guard !Task.isCancelled, let self, pendingSave == request else { return }
            pendingSave = nil
            manualError = "等待保存回执超时，请检查最新快照和日志。"
        }
    }

    private func closeInput() {
        try? commands?.close()
        commands = nil
        saveTimer?.cancel()
        pendingSave = nil
    }

    func stop() {
        guard let child, child.isRunning, !stopRequested || state == .unresponsive else { return }
        // Avoid racing the host's SIGTERM registration during a quick start/stop.
        let waitForReady = state == .starting
        stopRequested = true
        state = .stopping
        armWatchdog()
        if !waitForReady { child.terminate() }
    }

    private func armWatchdog() {
        watchdog?.cancel()
        watchdog = Task { [weak self, timeout] in
            try? await Task.sleep(for: .seconds(timeout))
            guard !Task.isCancelled, let self, isActive else { return }
            state = .unresponsive
        }
    }

    private func receive(_ line: String, structured: Bool) {
        let prefix = "@valley "
        guard structured, line.hasPrefix(prefix) else {
            if !line.isEmpty { log(line) }
            return
        }
        let payload = Data(line.dropFirst(prefix.count).utf8)
        let decoder = JSONDecoder()
        guard let event = try? decoder.decode(HostEvent.self, from: payload), event.v == 1 else {
            log("无法解析服务端状态，请检查版本。")
            return
        }
        switch event.event {
        case "ready", "status":
            guard let snapshot = try? decoder.decode(ServerStatus.self, from: payload),
                  event.event == "ready" || status != nil else { return }
            highestRevision = max(highestRevision, snapshot.revision, snapshot.savedRevision)
            if status?.savedRevision != snapshot.savedRevision {
                // Only inspect the manifest timestamp on ready or a new committed revision.
                let manifest = URL(fileURLWithPath: snapshot.data).appendingPathComponent("current.json")
                savedAt = try? manifest.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate
            }
            if status != snapshot { status = snapshot }
            if stopRequested {
                if event.event == "ready", let child, child.isRunning { child.terminate() }
            } else {
                if state != .running { state = .running }
                armWatchdog()
            }
        case "manualSaved", "manualFailed":
            guard let pending = pendingSave, pending == event.requestId else { return }
            saveTimer?.cancel()
            pendingSave = nil
            if event.event == "manualSaved", let id = event.saveId, UUID(uuidString: id) != nil,
               let revision = event.revision, revision >= requestedRevision {
                highestRevision = max(highestRevision, revision)
                manualRevision = revision
                savedAt = Date()
            } else {
                manualError = event.message ?? "未能确认手动保存，请检查日志。"
            }
        case "saved":
            if let id = event.saveId, UUID(uuidString: id) != nil { receipt = event.revision }
        case "error":
            errorMessage = event.message ?? "服务端报告错误"
        default:
            break
        }
    }

    private func finished(normal: Bool) {
        watchdog?.cancel()
        closeInput()
        child = nil
        if normal, errorMessage == nil, let receipt, status != nil, receipt >= highestRevision {
            savedAt = Date()
            finalRevision = receipt
            state = .stopped
        } else {
            if errorMessage == nil {
                errorMessage = normal ? "未确认最终存档，请检查日志。" : "服务端异常退出，请检查日志。"
            }
            state = .failed
        }
    }

    private func log(_ line: String) {
        if logs.count >= 150 { logs.removeFirst() }
        logs.append(String(line.prefix(2048)))
    }

    // Preserve split UTF-8 sequences. Drop oversized records in full rather
    // than parsing a truncated suffix as a new event.
    private nonisolated static func readLines(_ stream: FileHandle, emit: (String) -> Void) {
        var pending = Data()
        var oversized = false
        while true {
            let chunk = stream.availableData
            if chunk.isEmpty { break }
            for byte in chunk {
                if byte == 10 {
                    emit(oversized ? "已跳过过长的日志行。" : String(decoding: pending, as: UTF8.self))
                    pending.removeAll(keepingCapacity: true)
                    oversized = false
                } else if pending.count < 16384 {
                    pending.append(byte)
                } else {
                    oversized = true
                }
            }
        }
        if !oversized && !pending.isEmpty { emit(String(decoding: pending, as: UTF8.self)) }
    }
}
