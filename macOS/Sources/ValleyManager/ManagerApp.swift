import AppKit
import Combine
import SwiftUI

@main
@MainActor
struct ManagerApp: App {
    @NSApplicationDelegateAdaptor(ApplicationDelegate.self) private var delegate

    var body: some Scene {
        ManagerScenes(delegate: delegate)
    }
}

// NSApplicationDelegateAdaptor installs the delegate, but does not invalidate the
// menu bar label when its published state changes. Observe it at the scene level.
@MainActor
private struct ManagerScenes: Scene {
    @ObservedObject var delegate: ApplicationDelegate

    var body: some Scene {
        let state = delegate.trayState
        let count = MenuSummary(state: state, status: delegate.session.server.status).count
        MenuBarExtra {
            FarmMenuRoot(session: delegate.session) { delegate.reveal() }
        } label: {
            Text("\(Image(systemName: state.menuSymbol)) \(count)")
                .accessibilityLabel("Valley Manager · \(state.menuTitle) · \(count)")
        }
        .menuBarExtraStyle(.window)
        .commands {
            CommandGroup(after: .windowArrangement) {
                Button("显示农场") { delegate.reveal() }.keyboardShortcut("1")
            }
        }
    }
}

@MainActor
final class ApplicationDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate, ObservableObject {
    private(set) var window: NSWindow?
    let session: FarmSession
    @Published private(set) var trayState: ServerState = .idle

    override convenience init() {
        self.init(session: FarmSession())
    }

    init(session: FarmSession) {
        self.session = session
        super.init()
        // Rebind when another farm replaces the controller. Heartbeats do not rebuild the scene.
        session.$server.map { $0.$state }.switchToLatest().removeDuplicates().assign(to: &$trayState)
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.regular)
        DispatchQueue.main.async { self.reveal() }
    }

    func prepareWindow() -> NSWindow {
        if let window { return window }
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 964, height: 690),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
                              backing: .buffered, defer: false)
        window.delegate = self
        window.isReleasedWhenClosed = false
        window.title = "Valley Manager"
        window.titleVisibility = .hidden
        window.titlebarAppearsTransparent = true
        window.contentView = NSHostingView(rootView: ManagerRoot(session: session))
        window.minSize = NSSize(width: 856, height: 590)
        window.center()
        window.setFrameAutosaveName("ValleyManager.Main")
        self.window = window
        return window
    }

    func windowWillClose(_ notification: Notification) {
        guard let closing = notification.object as? NSWindow, closing === window else { return }
        closing.contentView = nil
        closing.delegate = nil
        window = nil
    }

    func reveal() {
        let window = prepareWindow()
        if window.isMiniaturized { window.deminiaturize(nil) }
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        reveal()
        return true
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        false
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard session.server.isActive else { return .terminateNow }
        reveal()
        let prompt = NSAlert()
        prompt.messageText = "保存并停止「\(session.farm.name)」？"
        prompt.informativeText = "退出将断开在线玩家。仅关闭窗口可让农场继续运行，可从菜单栏或程序坞重新打开。"
        prompt.addButton(withTitle: "保存、停服并退出")
        prompt.addButton(withTitle: "取消").keyEquivalent = "\u{1b}"
        guard prompt.runModal() == .alertFirstButtonReturn else { return .terminateCancel }
        guard session.server.isActive else { return session.server.state == .stopped ? .terminateNow : .terminateCancel }
        session.server.stop()
        Task { @MainActor in
            while session.server.isActive && session.server.state != .unresponsive {
                try? await Task.sleep(for: .milliseconds(150))
            }
            sender.reply(toApplicationShouldTerminate: session.server.state == .stopped)
        }
        return .terminateLater
    }
}

@MainActor
final class FarmSession: ObservableObject {
    @Published var farm: Farm
    @Published private(set) var server = ServerController()
    @Published var history: FarmHistory
    @Published var interfaces = Farm.interfaces()
    @Published var problem: String?
    @Published var feedback: String?
    private var observation: AnyCancellable?
    private var feedbackTask: Task<Void, Never>?

    init(history: FarmHistory = FarmHistory()) {
        self.history = history
        farm = history.items.first ?? .fresh()
        observeHost()
        if history.items.isEmpty { suggestPort() }
    }

    private func observeHost() {
        // A farm may become ready or stop while its window is closed.
        observation = server.$state.removeDuplicates().sink { [weak self] state in
            self?.record(state)
        }
    }

    var executable: URL? {
        let url = Bundle.main.resourceURL?.appendingPathComponent("Server/ValleyServer.Lan")
        if let url, FileManager.default.isExecutableFile(atPath: url.path) { return url }
        // Unbundled SwiftPM runs can opt in to a separate development host.
        guard Bundle.main.bundleURL.pathExtension != "app",
              let path = ProcessInfo.processInfo.environment["VALLEY_SERVER_EXECUTABLE"] else { return nil }
        return URL(fileURLWithPath: path)
    }

    func select(_ next: Farm) {
        guard !server.isActive else { return }
        problem = nil
        feedback = nil
        farm = next
        server = ServerController()
        observeHost()
        interfaces = Farm.interfaces()
    }

    func newFarm() {
        guard !server.isActive else { return }
        select(.fresh())
        suggestPort()
    }

    func suggestPort() {
        guard !server.isActive else { return }
        do {
            farm.port = String(try FarmPort.suggest(bind: farm.bind))
            problem = nil
        } catch { problem = error.localizedDescription }
    }

    func chooseFolder(existing: Bool) {
        guard !server.isActive else { return }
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
            let item = history.items.first { $0.directory.standardizedFileURL.path == directory.path }
                ?? Farm(name: directory.lastPathComponent, directory: directory, existing: true)
            guard item.hasManifest else { problem = "该目录没有 current.json，请选择完整的独立服存档。"; return }
            select(item)
        } else {
            farm.directory = directory
        }
    }

    func launch(copyOnly: Bool = false) {
        problem = nil
        interfaces = Farm.interfaces()
        guard let executable else { problem = "未找到独立服务端。请使用完整的 ValleyManager.app。"; return }
        do {
            // A command copied while running is for later use. Only probe when launching.
            if copyOnly {
                let args = try farm.arguments(interfaces: interfaces)
                copy(Farm.command(executable: executable, arguments: args), message: "已复制启动命令")
                return
            }
            guard !server.isActive else { return }
            var candidate = farm
            candidate.directory = try FarmDirectory.validate(farm.directory, active: [])
            let args = try candidate.arguments(interfaces: interfaces)
            try FarmPort.validate(candidate.udpPort, bind: candidate.bind)
            // Another process can still win the race. Wait for ready before reporting success.
            farm = candidate
            server.start(executable: executable, arguments: args)
        } catch { problem = error.localizedDescription }
    }

    private func record(_ state: ServerState) {
        guard [.running, .stopped, .failed].contains(state) else { return }
        let createdBeforeError = state == .failed && !farm.existing && farm.hasManifest
        var selected = farm
        if let status = server.status {
            selected.players = status.maxPlayers
            selected.lastSeason = status.season
            selected.separate = status.wallet == "separate"
            selected.practice = status.practice
        }
        history.remember(&selected)
        farm = selected
        if createdBeforeError { problem = "农场已创建，启动未完成。请检查端口和下方日志，重试将沿用这个存档。" }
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
