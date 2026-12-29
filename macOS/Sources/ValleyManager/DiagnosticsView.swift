import SwiftUI

struct DiagnosticsView: View {
    let report: DiagnosticExport
    @Environment(\.dismiss) private var dismiss
    @State private var saved: URL?
    @State private var failed = false

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Label("导出脱敏诊断", systemImage: "doc.text.magnifyingglass").font(.title2.bold())
            Text("以下是打开此窗口时的完整报告。包含版本、受管进程数和所选农场的状态。")
            Text("不含名称、路径、IP、具体端口、原始日志或存档内容。仅保存到所选文件夹，不会自动发送。")
                .foregroundStyle(.secondary)
            if let guidance = report.guidance {
                Label(guidance, systemImage: "info.circle")
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityLabel("本机建议。" + guidance)
            }
            ScrollView {
                Text(verbatim: String(decoding: report.data, as: UTF8.self))
                    .font(.system(.callout, design: .monospaced))
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(12)
            }
            .frame(height: 250)
            .background(Color(nsColor: .textBackgroundColor), in: RoundedRectangle(cornerRadius: 8))
            if failed {
                Label("保存失败，请另选可写的文件夹，避开农场存档目录。", systemImage: "exclamationmark.triangle")
                    .foregroundStyle(.orange)
            }
            HStack {
                if let saved {
                    Button {
                        NSWorkspace.shared.activateFileViewerSelecting([saved])
                    } label: {
                        Label("在访达中显示", systemImage: "folder")
                    }.buttonStyle(.link)
                }
                Spacer()
                Button(saved == nil ? "取消" : "完成") { dismiss() }.keyboardShortcut(.cancelAction)
                if saved == nil {
                    Button("保存 JSON…") { save() }.keyboardShortcut(.defaultAction)
                }
            }
        }
        .padding(24).frame(width: 520)
    }

    private func save() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.allowsMultipleSelection = false
        panel.prompt = "保存诊断"
        panel.message = "选择存放诊断报告的文件夹。同名文件将自动编号。"
        guard panel.runModal() == .OK, let directory = panel.url else { return }
        failed = false
        do { saved = try report.write(in: directory) }
        catch { failed = true }
    }
}
