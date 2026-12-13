import SwiftUI

/// UI-2 owns one process. A previously selected or stalled host is never a live endpoint.
struct MenuSummary {
    let count: String
    let address, occupancy, season: String?

    init(state: ServerState, status: ServerStatus?) {
        guard state == .running, let status else {
            count = state == .unresponsive ? "?" : "0"
            address = nil
            occupancy = nil
            season = nil
            return
        }
        count = "1"
        address = status.port == 24642 ? status.bind : "\(status.bind):\(status.port)"
        occupancy = "\(status.online) / \(status.maxPlayers) 人"
        season = Self.seasonName(status.season)
    }

    static func seasonName(_ value: Int?) -> String? {
        let names = ["春", "夏", "秋", "冬"]
        guard let value, names.indices.contains(value) else { return nil }
        return names[value]
    }

    static func rows(_ current: Farm, _ recent: [Farm], isActive: Bool = false) -> [Farm] {
        guard current.existing || isActive else { return recent }
        return [current] + recent.filter { $0.directory.standardizedFileURL.path != current.directory.standardizedFileURL.path }
    }
}

extension ServerState {
    var menuTitle: String {
        switch self {
        case .idle: return "待启动"
        case .running: return "运行中"
        case .starting: return "启动中"
        case .stopping: return "保存并停服中"
        case .stopped: return "已安全停服"
        case .unresponsive: return "状态失联"
        case .failed: return "运行失败"
        }
    }

    var menuSymbol: String {
        switch self {
        case .running: return "leaf.fill"
        case .idle, .stopped: return "leaf"
        case .starting, .stopping: return "hourglass"
        case .unresponsive, .failed: return "exclamationmark.triangle.fill"
        }
    }
}

struct FarmMenuRoot: View {
    @ObservedObject var session: FarmSession
    let reveal: () -> Void

    var body: some View {
        FarmMenu(session: session, server: session.server, reveal: reveal)
            .id(ObjectIdentifier(session.server))
    }
}

private struct FarmMenu: View {
    @ObservedObject var session: FarmSession
    @ObservedObject var server: ServerController
    let reveal: () -> Void
    @State private var confirming = false
    @Environment(\.colorScheme) private var scheme

    private var accent: Color { Color(hex: scheme == .dark ? 0x96D6B6 : 0x216F56) }
    private var live: MenuSummary { MenuSummary(state: server.state, status: server.status) }
    private var farms: [Farm] { MenuSummary.rows(session.farm, session.history.items, isActive: server.isActive) }
    private var subtitle: String {
        if let occupancy = live.occupancy {
            let phase = server.status?.online == 0 ? "空服暂停" : "运行中"
            return "\(live.count) 个农场\(phase) · 在线 \(occupancy)"
        }
        if server.state == .idle { return "暂无运行中的农场" }
        return server.state.menuTitle
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 10) {
                Image(systemName: server.state.menuSymbol)
                    .font(.title3).foregroundStyle(accent).frame(width: 32, height: 32)
                    .background(accent.opacity(0.12), in: RoundedRectangle(cornerRadius: 9))
                VStack(alignment: .leading, spacing: 3) {
                    Text("Valley Manager").font(.headline)
                    Text(subtitle).font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                Button {
                    session.select(.fresh())
                    reveal()
                } label: { Label("新建", systemImage: "plus") }
                .disabled(server.isActive)
                .help(server.isActive ? "请先停服，再创建另一座农场。" : "在主窗口新建农场")
            }
            Divider()
            if farms.isEmpty {
                Label("新建或打开一个农场后，就能在这里启停。", systemImage: "house")
                    .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    .padding(.vertical, 8)
            } else if farms.count > 4 {
                ScrollView { rows }.frame(height: 265)
            } else {
                rows
            }
            if confirming && server.isActive {
                VStack(alignment: .leading, spacing: 8) {
                    Text("停服会断开在线玩家。确认保存并停止吗？")
                        .font(.callout).fixedSize(horizontal: false, vertical: true)
                    HStack {
                        Button("取消") { confirming = false }
                        Button("保存并停服", role: .destructive) {
                            confirming = false
                            server.stop()
                        }
                    }
                }
            }
            if let problem = session.problem ?? server.errorMessage {
                Text(problem).font(.callout).foregroundStyle(.orange).lineLimit(3)
            } else if let feedback = session.feedback {
                Label(feedback, systemImage: "checkmark").foregroundStyle(accent)
            } else if server.state == .unresponsive {
                Text("暂时无法确认状态，进程仍受管理。").font(.callout).foregroundStyle(.orange)
            } else if server.isActive && farms.count > 1 {
                Text("当前仅支持一个运行中的农场。").font(.caption).foregroundStyle(.secondary)
            }
            Divider()
            HStack {
                Button { reveal() } label: { Label("打开主窗口", systemImage: "macwindow") }
                Spacer()
                Button("退出应用") { NSApplication.shared.terminate(nil) }
            }
            .buttonStyle(.plain)
        }
        .padding(15).frame(width: 364)
        .tint(accent)
        .onDisappear { confirming = false }
        .onChange(of: server.state) { _ in confirming = false }
    }

    private var rows: some View {
        VStack(spacing: 6) {
            ForEach(farms, id: \.directory) { farm in
                let selected = farm.directory == session.farm.directory
                let busy = selected && server.isActive
                HStack(spacing: 8) {
                    Button {
                        if !selected { session.select(farm) }
                        reveal()
                    } label: {
                        HStack(spacing: 9) {
                            Image(systemName: selected && live.address != nil ? "house.fill" : "house")
                                .foregroundStyle(selected ? accent : .secondary)
                            VStack(alignment: .leading, spacing: 4) {
                                Text(farm.name).fontWeight(.semibold).lineLimit(1).truncationMode(.middle)
                                Text(detail(farm, selected: selected)).font(.caption.monospacedDigit())
                                    .foregroundStyle(.secondary).lineLimit(1)
                            }
                            Spacer(minLength: 0)
                        }.contentShape(Rectangle())
                    }.buttonStyle(.plain).disabled(server.isActive && !selected)
                    if selected, let address = live.address {
                        Button { session.copy(address, message: "已复制 \(address)") } label: {
                            Image(systemName: "doc.on.doc")
                        }.help("复制地址 \(address)").accessibilityLabel("复制地址")
                    }
                    Button(busy ? "停服" : "启动") {
                        if busy {
                            if (server.status?.online ?? 0) > 0 || server.state == .unresponsive {
                                confirming = true
                            } else { server.stop() }
                        } else {
                            if !selected { session.select(farm) }
                            session.launch()
                        }
                    }
                    .disabled(server.isActive && (!selected || server.state == .stopping))
                    .help(busy ? "安全停服" : "启动 \(farm.name)")
                }
                .padding(10).frame(height: 58)
                .background(selected ? accent.opacity(0.1) : Color.primary.opacity(0.035),
                            in: RoundedRectangle(cornerRadius: 10))
            }
        }
    }

    private func detail(_ farm: Farm, selected: Bool) -> String {
        if selected, let occupancy = live.occupancy, let status = server.status {
            return "\(live.season ?? "—") · \(occupancy) · UDP \(status.port)"
        }
        let state = selected ? server.state.menuTitle : "待启动"
        let season = MenuSummary.seasonName(farm.lastSeason).map { "上次\($0)季 · " } ?? ""
        return "\(season)\(state) · UDP \(farm.port)"
    }
}
