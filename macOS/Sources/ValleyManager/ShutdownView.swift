import SwiftUI

struct ShutdownView: View {
    @ObservedObject var session: FarmSession

    private var confirming: Bool { session.shutdownPanel == .confirm }

    var body: some View {
        let entries = confirming ? session.shutdownPlan : session.shutdownResults
        let saved = entries.filter { if case .saved = $0.outcome { return true }; return false }.count
        VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 12) {
                Image(systemName: confirming ? "stop.circle" : "list.bullet.clipboard")
                    .font(.title).foregroundStyle(.secondary)
                VStack(alignment: .leading, spacing: 4) {
                    Text(confirming ? "安全停止 \(entries.count) 个农场？" : "本次停服结果")
                        .font(.title2.bold())
                    Text(confirming ? "在线玩家将断开连接。保存并停服后，管理器会保持打开。" :
                         "已确认保存 \(saved) / \(entries.count) · 在线人数按确认时记录")
                        .font(.callout).foregroundStyle(.secondary)
                }
            }
            if entries.isEmpty {
                Text("目前没有需要停止的农场。").foregroundStyle(.secondary)
            } else {
                ScrollView {
                    VStack(spacing: 0) {
                        ForEach(entries) { entry in
                            if entry.id != entries.first?.id { Divider() }
                            VStack(alignment: .leading, spacing: 6) {
                                HStack {
                                    Text(entry.name).fontWeight(.semibold).lineLimit(1)
                                        .truncationMode(.middle).help(entry.name)
                                    Spacer()
                                    Text(entry.detail).font(.callout.monospacedDigit())
                                        .foregroundStyle(.secondary).fixedSize()
                                }
                                if !confirming { outcome(entry) }
                            }.padding(.horizontal, 14).padding(.vertical, 12)
                        }
                    }
                }
                .frame(height: min(290, CGFloat(entries.count) * (confirming ? 48 : 80)))
                .background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 10))
            }
            HStack {
                if !confirming && session.shutdownPending {
                    ProgressView().controlSize(.small)
                    Text("关闭面板不会中断保存。").foregroundStyle(.secondary)
                }
                Spacer()
                if confirming {
                    Button("取消") { session.shutdownPanel = nil }.keyboardShortcut(.cancelAction)
                    Button("保存并全部停服", role: .destructive) {
                        if session.stopAll(confirming: entries) { session.shutdownPanel = .results }
                    }.disabled(entries.isEmpty || session.shutdownPending)
                } else {
                    Button(session.shutdownPending ? "后台继续" : "完成") { session.shutdownPanel = nil }
                        .keyboardShortcut(.defaultAction)
                }
            }.controlSize(.large)
        }
        .padding(24).frame(width: 490)
    }

    @ViewBuilder private func outcome(_ entry: ShutdownEntry) -> some View {
        switch entry.outcome {
        case .waiting:
            Label("等待保存回执和进程退出…", systemImage: "hourglass").foregroundStyle(.secondary)
        case let .saved(revision):
            Label("快照 #\(String(revision)) 已保存，已安全停服", systemImage: "checkmark.circle.fill")
                .foregroundStyle(.green)
        case let .failed(reason):
            warning("未确认保存 · \(reason)", for: entry)
        case .unresponsive:
            warning("等待超时，进程可能仍在运行。请勿重复启动。", for: entry)
        }
    }

    private func warning(_ text: String, for entry: ShutdownEntry) -> some View {
        HStack(alignment: .top) {
            Label(text, systemImage: "exclamationmark.triangle.fill")
                .foregroundStyle(.orange).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
            Spacer()
            if let host = session.instances.first(where: { $0.id == entry.id }) {
                Button("查看农场") {
                    session.shutdownPanel = nil
                    session.select(host)
                }.fixedSize()
            }
        }
    }
}
