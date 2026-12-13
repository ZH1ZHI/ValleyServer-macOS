import AppKit
import Combine
import SwiftUI

@main
@MainActor
struct ManagerApp {
    static func main() {
        let app = NSApplication.shared
        let delegate = ApplicationDelegate()
        app.setActivationPolicy(.regular)
        app.delegate = delegate
        withExtendedLifetime(delegate) { app.run() }
    }
}

@MainActor
private final class ApplicationDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 964, height: 690),
                                  styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
                                  backing: .buffered, defer: false)
    private let session = FarmSession()

    func applicationDidFinishLaunching(_ notification: Notification) {
        let menu = NSMenu()
        func submenu(_ title: String) -> NSMenu {
            let item = menu.addItem(withTitle: title, action: nil, keyEquivalent: "")
            let submenu = NSMenu(title: title)
            item.submenu = submenu
            return submenu
        }
        let app = submenu("Valley Manager")
        app.addItem(withTitle: "关于 Valley Manager", action: #selector(NSApp.orderFrontStandardAboutPanel(_:)), keyEquivalent: "")
        app.addItem(.separator())
        app.addItem(withTitle: "隐藏窗口", action: #selector(NSApp.hide(_:)), keyEquivalent: "h")
        app.addItem(withTitle: "退出 Valley Manager", action: #selector(NSApp.terminate(_:)), keyEquivalent: "q")
        let edit = submenu("编辑")
        for (name, action, key) in [("撤销", "undo:", "z"), ("剪切", "cut:", "x"), ("复制", "copy:", "c"),
                                     ("粘贴", "paste:", "v"), ("全选", "selectAll:", "a")] {
            edit.addItem(withTitle: name, action: Selector(action), keyEquivalent: key)
        }
        let windows = submenu("窗口")
        windows.addItem(withTitle: "显示农场", action: #selector(reveal), keyEquivalent: "1").target = self
        windows.addItem(withTitle: "关闭窗口", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        windows.addItem(withTitle: "最小化", action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
        NSApp.mainMenu = menu
        window.delegate = self
        window.isReleasedWhenClosed = false
        window.title = "Valley Manager"
        window.titleVisibility = .hidden
        window.titlebarAppearsTransparent = true
        window.contentView = NSHostingView(rootView: ManagerRoot(session: session))
        window.minSize = NSSize(width: 856, height: 590)
        window.center()
        window.setFrameAutosaveName("ValleyManager.Main")
        reveal()
    }

    @objc private func reveal() {
        window.deminiaturize(nil)
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        reveal()
        return true
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        !session.server.isActive
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard session.server.isActive else { return .terminateNow }
        reveal()
        let prompt = NSAlert()
        prompt.messageText = "保存并停止「\(session.farm.name)」？"
        prompt.informativeText = "退出将断开在线玩家。仅关闭窗口可让农场继续运行，点击程序坞图标可重新打开。"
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
            let args = try farm.arguments(interfaces: interfaces)
            if copyOnly {
                copy(Farm.command(executable: executable, arguments: args), message: "已复制启动命令")
            } else if !server.isActive {
                server.start(executable: executable, arguments: args)
            }
        } catch { problem = error.localizedDescription }
    }

    private func record(_ state: ServerState) {
        guard [.running, .stopped, .failed].contains(state) else { return }
        let createdBeforeError = state == .failed && !farm.existing && farm.hasManifest
        var selected = farm
        if let status = server.status {
            selected.players = status.maxPlayers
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
