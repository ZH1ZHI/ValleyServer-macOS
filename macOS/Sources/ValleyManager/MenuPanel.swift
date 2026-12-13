import SwiftUI

/// Never present a stale address as a live endpoint.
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

    @State private var confirming: FarmInstance?
    @Environment(\.colorScheme) private var scheme

    private var accent: Color { Color(hex: scheme == .dark ? 0x96D6B6 : 0x216F56) }
    private var farms: [FarmInstance] { session.rows }
    private var subtitle: String {
        let live = farms.compactMap(\.live)
        let uncertain = session.active.count - live.count
        if live.isEmpty { return session.active.isEmpty ? "暂无运行中的农场" : session.tray.state.menuTitle }
        let total = live.reduce(0) { $0 + $1.online }
        let slots = live.reduce(0) { $0 + $1.maxPlayers }
        let phase = total == 0 ? "空服暂停" : "运行中"
        return "\(live.count) 个农场\(phase) · 在线 \(total) / \(slots)" + (uncertain > 0 ? " · \(uncertain) 待确认" : "")
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 10) {
                Image(systemName: session.tray.state.menuSymbol)
                    .font(.title3).foregroundStyle(accent).frame(width: 32, height: 32)
                    .background(accent.opacity(0.12), in: RoundedRectangle(cornerRadius: 9))
                VStack(alignment: .leading, spacing: 3) {
                    Text("Valley Manager").font(.headline)
                    Text(subtitle).font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                Button {
                    session.newFarm()
                    reveal()
                } label: { Label("新建", systemImage: "plus") }
                .help("在主窗口新建农场")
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
            if let host = confirming, host.server.isActive {
                VStack(alignment: .leading, spacing: 8) {
                    Text("确认保存并停止「\(host.farm.name)」（UDP \(host.farm.port)）？在线玩家将断开。")
                        .font(.callout).fixedSize(horizontal: false, vertical: true)
                    HStack {
                        Button("取消") { confirming = nil }
                        Button("保存并停服", role: .destructive) {
                            confirming = nil
                            host.server.stop()
                        }
                    }
                }
            }
            if let problem = session.problem ?? session.server.errorMessage {
                Text(problem).font(.callout).foregroundStyle(.orange).lineLimit(3)
            } else if let feedback = session.feedback {
                Label(feedback, systemImage: "checkmark").foregroundStyle(accent)
            } else if session.tray.state == .unresponsive {
                Text("部分农场状态失联，请查看对应日志。").font(.callout).foregroundStyle(.orange)
            }
            Divider()
            HStack {
                Button { reveal() } label: { Label("打开主窗口", systemImage: "macwindow") }
                Spacer()
                if !session.active.isEmpty || !session.shutdownResults.isEmpty {
                    Button(session.shutdownPending ? "停服进度" : session.active.isEmpty ? "停服结果" : "全部安全停服…") {
                        reveal()
                        session.shutdownPanel = session.shutdownPending || session.active.isEmpty ? .results : .confirm
                    }.disabled(confirming != nil || session.shutdownPanel != nil)
                    Spacer()
                }
                Button("退出应用") { NSApplication.shared.terminate(nil) }
            }
            .buttonStyle(.plain)
        }
        .disabled(session.storageHost != nil || session.diagnostics != nil)
        .padding(15).frame(width: 364)
        .tint(accent)
        .onDisappear { confirming = nil }
        .onChange(of: confirming?.server.state) { state in
            if state == .stopped || state == .failed || state == .stopping { confirming = nil }
        }
    }

    private var rows: some View {
        VStack(spacing: 6) {
            ForEach(farms) { host in
                let farm = host.farm
                let live = host.menu
                let server = host.server
                let selected = host === session.selected
                let busy = server.isActive
                HStack(spacing: 8) {
                    Button {
                        if !selected { session.select(host) }
                        reveal()
                    } label: {
                        HStack(spacing: 9) {
                            Image(systemName: live.address != nil ? "house.fill" : "house")
                                .foregroundStyle(selected ? accent : .secondary)
                            VStack(alignment: .leading, spacing: 4) {
                                Text(farm.name).fontWeight(.semibold).lineLimit(1).truncationMode(.middle)
                                Text(detail(host)).font(.caption.monospacedDigit())
                                    .foregroundStyle(.secondary).lineLimit(1)
                            }
                            Spacer(minLength: 0)
                        }.contentShape(Rectangle())
                    }.buttonStyle(.plain)
                    if let address = live.address {
                        Button { session.copy(address, message: "已复制 \(address)") } label: {
                            Image(systemName: "doc.on.doc")
                        }.help("复制地址 \(address)").accessibilityLabel("复制地址")
                    }
                    Button(busy ? "停服" : "启动") {
                        if busy {
                            if (server.status?.online ?? 0) > 0 || server.state == .unresponsive {
                                confirming = host
                            } else { server.stop() }
                        } else {
                            if !selected { session.select(host) }
                            session.launch()
                            if session.problem != nil { reveal() }
                        }
                    }
                    .disabled(server.state == .stopping || confirming != nil || session.shutdownPanel != nil)
                    .help(busy ? "安全停服" : "启动 \(farm.name)")
                }
                .padding(10).frame(height: 58)
                .background(selected ? accent.opacity(0.1) : Color.primary.opacity(0.035),
                            in: RoundedRectangle(cornerRadius: 10))
            }
        }
    }

    private func detail(_ host: FarmInstance) -> String {
        let farm = host.farm
        let live = host.menu
        if let occupancy = live.occupancy, let status = host.live {
            return "\(live.season ?? "—") · \(occupancy) · UDP \(status.port)"
        }
        let state = host.server.state.menuTitle
        let season = MenuSummary.seasonName(farm.lastSeason).map { "上次\($0)季 · " } ?? ""
        return "\(season)\(state) · UDP \(farm.port)"
    }
}
