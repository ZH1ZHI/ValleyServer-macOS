import AppKit
import Combine

/// A stable owner, even while the user edits a different farm or closes the window.
@MainActor
final class FarmInstance: Identifiable {
    let id = UUID()
    var farm: Farm
    let server = ServerController()
    var problem: String?
    var lastBackup: URL?
    var observations: Set<AnyCancellable> = []

    init(_ farm: Farm) { self.farm = farm }

    var live: ServerStatus? { server.state == .running ? server.status : nil }
    var menu: MenuSummary { MenuSummary(state: server.state, status: server.status) }
}

struct TraySummary: Equatable {
    let state: ServerState
    let count: String

    init(_ states: [ServerState], fallback: ServerState) {
        let running = states.filter { $0 == .running }.count
        if states.contains(.unresponsive) {
            count = running == 0 ? "?" : "\(running)+?"
            state = .unresponsive
        } else {
            count = String(running)
            if running > 0 { state = .running }
            else if states.contains(.starting) { state = .starting }
            else if states.contains(.stopping) { state = .stopping }
            else { state = fallback }
        }
    }
}

@MainActor
final class FarmSession: ObservableObject {
    @Published private(set) var selected: FarmInstance
    @Published private(set) var instances: [FarmInstance]
    @Published private(set) var tray = TraySummary([], fallback: .idle)
    @Published private(set) var history: FarmHistory
    @Published var interfaces = Farm.interfaces()
    @Published var feedback: String?
    @Published private(set) var shutdownResults: [ShutdownEntry] = []
    @Published var storageHost: FarmInstance?
    @Published var diagnostics: DiagnosticExport?
    @Published var shutdownPanel: ShutdownPanel?
    private var feedbackTask: Task<Void, Never>?

    var farm: Farm {
        get { selected.farm }
        set { objectWillChange.send(); selected.farm = newValue }
    }
    var problem: String? {
        get { selected.problem }
        set { objectWillChange.send(); selected.problem = newValue }
    }
    var server: ServerController { selected.server }
    var active: [FarmInstance] { instances.filter { $0.server.isActive } }
    var shutdownPlan: [ShutdownEntry] {
        active.map { ShutdownEntry(id: $0.id, name: $0.farm.name, port: $0.farm.port, online: $0.live?.online) }
    }

    var shutdownPending: Bool { shutdownResults.contains { $0.outcome == .waiting } }

    @discardableResult
    func stopAll(confirming plan: [ShutdownEntry]) -> Bool {
        guard !shutdownPending, !plan.isEmpty, plan == shutdownPlan else { return false }
        let targets = active
        shutdownResults = plan
        for host in targets { host.server.stop() }
        return true
    }

    var reservedPorts: Set<Int> { Set(active.compactMap { Int($0.farm.port) }) }
    var livePorts: [Int] { instances.compactMap { $0.live?.port }.sorted() }
    var rows: [FarmInstance] {
        instances.filter { $0.farm.existing || $0.server.isActive || $0.server.state == .failed }
    }

    init(history: FarmHistory = FarmHistory()) {
        self.history = history
        let initial = history.items.isEmpty ? [Farm.fresh()] : history.items
        let hosts = initial.map { FarmInstance($0) }
        selected = hosts[0]
        instances = hosts
        for host in hosts { observe(host) }
        if history.items.isEmpty { suggestPort() }
    }

    private func observe(_ host: FarmInstance) {
        host.server.$state.removeDuplicates().sink { [weak self, weak host] state in
            guard let self, let host else { return }
            if let index = self.shutdownResults.firstIndex(where: { $0.id == host.id }) {
                var entry = self.shutdownResults[index]
                entry.update(state: state, revision: host.server.finalRevision, error: host.server.errorMessage)
                if self.shutdownResults[index] != entry { self.shutdownResults[index] = entry }
            }
            self.record(host, state: state)
            // Published sends the incoming value before the controller property changes.
            self.refreshTray(changing: host, to: state)
        }.store(in: &host.observations)
        // The selected dashboard observes the whole controller. Background farms update
        // the list only when the fields visible there change.
        host.server.$status.removeDuplicates { a, b in
            a?.online == b?.online && a?.season == b?.season && a?.port == b?.port
        }.dropFirst().sink { [weak self] _ in
            self?.objectWillChange.send()
        }.store(in: &host.observations)
    }

    private func refreshTray(changing host: FarmInstance, to state: ServerState) {
        let states = active.map { $0 === host ? state : $0.server.state }
        let fallback = selected === host ? state : server.state
        tray = TraySummary(states, fallback: fallback)
    }

    var executable: URL? {
        let url = Bundle.main.resourceURL?.appendingPathComponent("Server/ValleyServer.Lan")
        if let url, FileManager.default.isExecutableFile(atPath: url.path) { return url }
        guard Bundle.main.bundleURL.pathExtension != "app",
              let path = ProcessInfo.processInfo.environment["VALLEY_SERVER_EXECUTABLE"] else { return nil }
        return URL(fileURLWithPath: path)
    }

    func select(_ host: FarmInstance) {
        guard instances.contains(where: { $0 === host }) else { return }
        selected = host
        feedback = nil
        interfaces = Farm.interfaces()
        refreshTray(changing: host, to: host.server.state)
    }

    func select(_ next: Farm) {
        let path = next.directory.standardizedFileURL.path
        if let match = instances.first(where: { $0.farm.directory.standardizedFileURL.path == path }) {
            select(match)
            return
        }
        // Never drop a starting, running, stalled or failed process from the registry.
        instances.removeAll { !$0.farm.existing && !$0.server.isActive && $0.server.state == .idle }
        let host = FarmInstance(next)
        instances.append(host)
        observe(host)
        select(host)
    }

    func openRestored(_ directory: URL) {
        var copy = Farm(name: "恢复的农场 · " + String(directory.lastPathComponent.suffix(6)),
                        directory: directory, existing: true)
        history.remember(&copy)
        select(copy)
        suggestPort()
    }

    func newFarm() {
        var draft = Farm.fresh()
        let names = Set(rows.map { $0.farm.name })
        var suffix = 1
        while names.contains(draft.name) {
            suffix += 1
            draft.name = "我的农场 \(suffix)"
        }
        select(draft)
        suggestPort()
    }

    func suggestPort() {
        guard !server.isActive else { return }
        do {
            farm.port = String(try FarmPort.suggest(bind: farm.bind, excluding: reservedPorts))
            problem = nil
        } catch { problem = error.localizedDescription }
    }

    func chooseFolder(existing: Bool) {
        guard existing || !server.isActive else { return }
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = !existing
        panel.allowsMultipleSelection = false
        panel.prompt = existing ? "打开农场" : "选择空目录"
        panel.message = existing ? "选择含 current.json 的独立服存档目录。" : "请选择空目录，已有存档请通过「打开农场」载入。"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        let directory = url.resolvingSymlinksInPath()
        if existing {
            let item = Farm(name: directory.lastPathComponent, directory: directory, existing: true)
            guard item.hasManifest else { problem = "该目录没有 current.json，请选择完整的独立服存档。"; return }
            select(item)
        } else {
            do {
                let target = try FarmDirectory.validate(directory, active: instances.filter { $0 !== selected }.map { $0.farm.directory })
                farm.directory = target
                problem = nil
            } catch { problem = error.localizedDescription }
        }
    }

    func launch(copyOnly: Bool = false) {
        problem = nil
        interfaces = Farm.interfaces()
        guard let executable else { problem = "未找到独立服务端。请使用完整的 ValleyManager.app。"; return }
        do {
            if copyOnly {
                let args = try farm.arguments(interfaces: interfaces)
                copy(Farm.command(executable: executable, arguments: args), message: "已复制启动命令")
                return
            }
            guard !server.isActive else { return }
            var candidate = farm
            candidate.directory = try FarmDirectory.validate(farm.directory, active: active.map { $0.farm.directory })
            let args = try candidate.arguments(interfaces: interfaces)
            try FarmPort.validate(candidate.udpPort, bind: candidate.bind, excluding: reservedPorts)
            farm = candidate
            server.start(executable: executable, arguments: args + ["--manager-input"])
        } catch { problem = error.localizedDescription }
    }

    private func record(_ host: FarmInstance, state: ServerState) {
        guard [.running, .stopped, .failed].contains(state) else { return }
        let createdBeforeError = state == .failed && !host.farm.existing && host.farm.hasManifest
        if let status = host.server.status {
            host.farm.players = status.maxPlayers
            host.farm.lastSeason = status.season
            host.farm.separate = status.wallet == "separate"
            host.farm.practice = status.practice
        }
        history.remember(&host.farm)
        if createdBeforeError {
            host.problem = "农场已创建，启动未完成。请检查端口和下方日志，重试将沿用这个存档。"
        }
    }

    func recordExpansion(_ host: FarmInstance, players: Int, backup: URL) {
        guard !host.server.isActive else { return }
        host.server.clearOfflineStatus()
        host.farm.players = players
        host.lastBackup = backup
        history.remember(&host.farm)
    }

    func previewDiagnostics() {
        do {
            let snapshot = Diagnostics(host: selected, activeHosts: active.count)
            diagnostics = DiagnosticExport(data: try snapshot.encoded())
        } catch { feedback = "无法生成诊断报告" }
    }

    func copy(_ value: String, message: String) {
        let board = NSPasteboard.general
        board.clearContents()
        feedback = board.setString(value, forType: .string) ? message : "未能写入剪贴板"
        feedbackTask?.cancel()
        feedbackTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(2))
            if !Task.isCancelled { self?.feedback = nil }
        }
    }
}
