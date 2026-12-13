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
        let count = delegate.tray.count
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
    @Published private(set) var tray = TraySummary([], fallback: .idle)
    var trayState: ServerState { tray.state }

    override convenience init() {
        self.init(session: FarmSession())
    }

    init(session: FarmSession) {
        self.session = session
        super.init()
        session.$tray.removeDuplicates().assign(to: &$tray)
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
        if session.storageHost != nil || session.diagnostics != nil { reveal(); return .terminateCancel }
        if session.shutdownPending || session.shutdownPanel != nil {
            reveal()
            if session.shutdownPending { session.shutdownPanel = .results }
            return .terminateCancel
        }
        let plan = session.shutdownPlan
        let hosts = session.active
        guard !hosts.isEmpty else { return .terminateNow }
        reveal()
        let prompt = NSAlert()
        prompt.messageText = "保存并停止 \(hosts.count) 个农场后退出？"
        prompt.informativeText = plan.map { "\($0.name) · \($0.detail)" }.joined(separator: "\n") +
            "\n\n退出将断开在线玩家。仅关闭窗口可让农场继续运行。"
        prompt.addButton(withTitle: "保存、停服并退出")
        prompt.addButton(withTitle: "取消").keyEquivalent = "\u{1b}"
        guard prompt.runModal() == .alertFirstButtonReturn else { return .terminateCancel }
        guard session.stopAll(confirming: plan) else {
            session.shutdownPanel = .confirm
            return .terminateCancel
        }
        Task { @MainActor in
            while hosts.contains(where: { $0.server.isActive && $0.server.state != .unresponsive }) {
                try? await Task.sleep(for: .milliseconds(150))
            }
            if let failure = hosts.first(where: { $0.server.state != .stopped }) {
                session.select(failure)
                session.shutdownPanel = .results
            }
            sender.reply(toApplicationShouldTerminate: session.active.isEmpty && hosts.allSatisfy { $0.server.state == .stopped })
        }
        return .terminateLater
    }
}
