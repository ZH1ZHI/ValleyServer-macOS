import SwiftUI

struct StorageView: View {
    @ObservedObject var session: FarmSession
    let host: FarmInstance
    @ObservedObject var server: ServerController

    @State private var size = "正在统计…"
    @State private var busy = false
    @State private var failure: String?
    @State private var backup: URL?
    @State private var restored: URL?
    @State private var fallback: (URL, String)?
    @State private var askFallback = false

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Label("存档管理", systemImage: "archivebox").font(.title2.bold())
            if host.farm.existing {
                VStack(alignment: .leading, spacing: 10) {
                    HStack {
                        Text(host.farm.name).font(.headline).lineLimit(1)
                        Spacer()
                        Text("存档占用 · \(size)").monospacedDigit()
                        Button { refresh() } label: { Image(systemName: "arrow.clockwise") }
                            .help("重新统计文件大小")
                    }
                    HStack {
                        folder(host.farm.directory)
                        Spacer()
                        Button("备份整个目录") { transfer(host.farm.directory, .backup) }
                            .disabled(server.isActive)
                    }
                    Text(server.isActive ? "请先安全停服，再备份整个目录。" : "备份保存在本机 ValleyServer/Backups 目录。")
                        .foregroundStyle(.secondary).font(.callout)
                }.padding(14).background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 10))
            }
            VStack(alignment: .leading, spacing: 9) {
                Text("恢复到新农场").font(.headline)
                Text("选择含 current.json 的完整目录。校验成功后创建新副本，保留原档和备份。")
                    .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                if let backup {
                    HStack {
                        folder(backup)
                        Spacer()
                        Button("恢复此备份") { transfer(backup, .restore) }
                    }
                }
                Button("从备份恢复…") { chooseBackup() }
            }
            if busy {
                HStack { ProgressView().controlSize(.small); Text("正在复制并校验存档，请稍候…") }
            } else if let failure {
                Label(failure, systemImage: "exclamationmark.triangle").foregroundStyle(.orange)
                    .textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
            }
            Divider()
            HStack {
                Spacer()
                Button("完成") { session.storageHost = nil }.keyboardShortcut(.defaultAction)
            }
        }
        .disabled(busy || restored != nil)
        .padding(24).frame(width: 510)
        .interactiveDismissDisabled(busy)
        .onAppear { backup = host.lastBackup; refresh() }
        .alert("当前快照损坏，恢复上一代？", isPresented: $askFallback) {
            Button("取消", role: .cancel) { fallback = nil }
            Button("从上一代恢复") {
                if let (source, digest) = fallback { transfer(source, .restore, approval: digest) }
                fallback = nil
            }
        } message: {
            Text("上一代快照已通过校验。使用它会缺少此后的进度，只会创建新农场。")
        }
    }

    private func folder(_ path: URL) -> some View {
        Button { NSWorkspace.shared.activateFileViewerSelecting([path]) } label: {
            Label(path.lastPathComponent, systemImage: "folder")
                .lineLimit(1).truncationMode(.middle)
        }.buttonStyle(.link).help("在访达中显示 \(path.path)")
    }

    private func refresh() {
        guard host.farm.existing else { return }
        let source = host.farm.directory
        Task {
            let bytes = await Task.detached { try? FarmArchive.usage(source) }.value
            size = bytes.map { ByteCountFormatter.string(fromByteCount: $0, countStyle: .file) } ?? "无法读取"
        }
    }

    private func chooseBackup() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.directoryURL = FarmArchive.backups
        panel.prompt = "校验并恢复"
        panel.message = "选择一个备份目录，恢复到新的独立服农场。"
        if panel.runModal() == .OK, let url = panel.url { transfer(url, .restore) }
    }

    private func transfer(_ source: URL, _ mode: FarmArchive.Mode, approval: String? = nil) {
        guard !busy, let exe = session.executable else { failure = "未找到内置服务端。"; return }
        let root = mode == .backup ? FarmArchive.backups : Farm.base
        let name = host.farm.name
        busy = true
        failure = nil
        Task {
            defer { busy = false }
            do {
                let url = try await Task.detached {
                    try FarmArchive.copy(source, into: root, mode: mode, verifier: exe,
                                         approvedPrevious: approval, name: name)
                }.value
                if mode == .backup {
                    host.lastBackup = url
                    backup = url
                } else {
                    restored = url
                    session.storageHost = nil
                    session.openRestored(url)
                }
            } catch let available as FarmArchive.Fallback {
                fallback = (source, available.digest)
                askFallback = true
            } catch { failure = error.localizedDescription }
        }
    }
}
