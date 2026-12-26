import SwiftUI

struct ManagerRoot: View {
    @ObservedObject var session: FarmSession

    var body: some View {
        ZStack {
            FarmView(session: session, server: session.server)
                .id(ObjectIdentifier(session.server))
                .ignoresSafeArea()
        }
        .sheet(item: $session.diagnostics) { DiagnosticsView(report: $0) }
        .sheet(item: $session.storageHost) { host in
            StorageView(session: session, host: host, server: host.server)
        }
        .sheet(isPresented: Binding(
            get: { session.shutdownPanel != nil },
            set: { if !$0 { session.shutdownPanel = nil } }
        )) { ShutdownView(session: session) }
    }
}

private struct FarmView: View {
    @ObservedObject var session: FarmSession
    @ObservedObject var server: ServerController
    @Environment(\.colorScheme) private var scheme
    @State private var advanced = false
    @State private var showLogs = false
    @State private var confirmStop = false
    private var farm: Farm { session.farm }
    private var farms: [FarmInstance] { session.rows }
    private var snapshot: ServerStatus? { server.status }
    private var accent: Color { Color(hex: scheme == .dark ? 0x96D6B6 : 0x216F56) }
    private var dashboard: FarmDashboard? { FarmDashboard(snapshot, state: server.state) }
    private var available: Bool { dashboard != nil }
    private var statusText: String {
        switch server.state {
        case .idle: return farm.existing ? "待启动" : "待创建"
        case .starting: return "正在启动"
        case .stopping: return "停服保存中"
        case .unresponsive: return "状态失联"
        case .failed: return "运行失败"
        case .stopped: return "已安全停服"
        case .running:
            if snapshot?.saving == true { return "正在保存" }
            if snapshot?.phase == "transitionPending" { return "跨日结算" }
            return snapshot?.online == 0 ? "运行中 · 空服暂停" : "运行中"
        }
    }

    var body: some View {
        HStack(spacing: 0) {
            sidebar
            Divider()
            VStack(spacing: 0) {
                ScrollView {
                    VStack(alignment: .leading, spacing: 15) {
                        banner
                        if let message = session.problem ?? server.errorMessage {
                            Label(message, systemImage: "exclamationmark.triangle.fill")
                                .foregroundStyle(.orange).fixedSize(horizontal: false, vertical: true)
                                .textSelection(.enabled)
                        }
                        if server.state == .unresponsive {
                            Text("长时间未收到状态。服务端可能仍在运行，请检查日志，勿重复开服。")
                                .foregroundStyle(.orange)
                        }
                        if let dashboard {
                            running(dashboard)
                        } else if server.isActive {
                            if server.state != .unresponsive {
                                ProgressView(server.state == .stopping ? "正在等待保存回执和进程退出…" : "等待服务端报告监听地址…")
                                    .controlSize(.small).padding()
                            }
                        } else {
                            settings
                            network
                        }
                        logPanel
                    }
                    .padding(.horizontal, 26).padding(.top, 38).padding(.bottom, 20)
                }
                Divider()
                footer
            }
            .background(Color(nsColor: .windowBackgroundColor))
        }
        .tint(accent)
        .onAppear {
            if server.state == .failed || server.state == .unresponsive { showLogs = true }
        }
        .onChange(of: server.state) { state in
            if state == .failed || state == .unresponsive { advanced = true; showLogs = true }
        }
        .alert("确认安全停服？", isPresented: $confirmStop) {
            Button("取消", role: .cancel) {}
            Button("保存并停服", role: .destructive) { server.stop() }
        } message: {
            if let dashboard {
                Text("当前有 \(dashboard.status.online) 人在线。停服将断开连接并保存农场。")
            } else {
                Text("当前在线人数未知。停服将断开连接并保存农场。")
            }
        }
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 10) {
                Image(systemName: "leaf.fill").font(.title2).foregroundStyle(.white)
                    .frame(width: 38, height: 38).background(Color(hex: 0x246A50), in: RoundedRectangle(cornerRadius: 11))
                VStack(alignment: .leading, spacing: 2) {
                    Text("Valley Manager").font(.system(size: 16, weight: .bold, design: .rounded))
                    Text("独立联机版  ·  \(ServerStatus.supportedProtocol)").font(.caption).foregroundStyle(.secondary)
                }
            }.padding(.bottom, 5)
            Group {
                Button { session.newFarm() } label: { Label("新建农场", systemImage: "plus.circle") }
                    .keyboardShortcut("n")
                Button { session.storageHost = session.selected } label: { Label("存档管理…", systemImage: "archivebox") }
                Button { session.chooseFolder(existing: true) } label: { Label("打开农场…", systemImage: "folder") }
                    .keyboardShortcut("o")
                Button { session.previewDiagnostics() } label: {
                    Label("导出诊断…", systemImage: "doc.text.magnifyingglass")
                }.help("预览并保存所选农场的脱敏报告")
            }.buttonStyle(.plain).font(.body.weight(.medium)).padding(.leading, 5)
            Divider()
            HStack {
                Text("农场列表")
                Spacer()
                Text("\(farms.count)").monospacedDigit()
            }.font(.caption.weight(.medium)).foregroundStyle(.secondary)
            ScrollView {
                if farms.isEmpty {
                    Text("启动后，农场会出现在这里。")
                        .font(.callout).foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .leading)
                }
                ForEach(farms) { farmRow($0) }
            }
            Spacer(minLength: 0)
            if !session.shutdownResults.isEmpty {
                Button {
                    session.shutdownPanel = .results
                } label: {
                    Label(session.shutdownPending ? "查看停服进度" : "上次停服结果", systemImage: "list.bullet.clipboard")
                }.buttonStyle(.plain)
            }
            if !session.active.isEmpty {
                Button {
                    session.shutdownPanel = .confirm
                } label: {
                    Label("全部安全停服…", systemImage: "stop.circle")
                        .frame(maxWidth: .infinity)
                }.controlSize(.large).disabled(session.shutdownPending)
                Text("关窗后继续运行。可从菜单栏查看农场和安全停服。").font(.caption)
                    .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            Divider()
            HStack {
                Label("活跃端口", systemImage: "network")
                Spacer()
                let ports = session.livePorts.map(String.init).joined(separator: "、")
                Text(ports.isEmpty ? (session.active.isEmpty ? "无" : "待确认") : ports)
                    .monospacedDigit().foregroundStyle(accent).lineLimit(2)
                    .multilineTextAlignment(.trailing).help("UDP " + ports)
            }.foregroundStyle(.secondary).font(.callout)
        }
        .padding(.top, 48).padding(.horizontal, 18).padding(.bottom, 20)
        .frame(width: 218).frame(maxHeight: .infinity)
        .background(Color(hex: scheme == .dark ? 0x1E2927 : 0xE8EFEB))
    }

    private func farmRow(_ instance: FarmInstance) -> some View {
        let item = instance.farm
        let selected = instance === session.selected
        let live = instance.live
        let season = MenuSummary.seasonName(item.lastSeason).map { "上次\($0)季 · " } ?? ""
        return Button {
            session.select(instance)
        } label: {
            HStack {
                Image(systemName: "house.fill").foregroundStyle(accent)
                VStack(alignment: .leading, spacing: 2) {
                    Text(item.name).lineLimit(1).fontWeight(.medium)
                    Group {
                        if let live {
                            Text("UDP \(String(live.port)) · \(live.online)/\(live.maxPlayers) 人")
                        } else {
                            let state = instance.server.state
                            Text(state == .idle ? "\(season)UDP \(item.port)" : state.menuTitle + " · \(item.port)")
                        }
                    }.font(.caption.monospacedDigit()).foregroundStyle(.secondary).lineLimit(1)
                }
                Spacer(minLength: 0)
                if live != nil { Circle().fill(accent).frame(width: 7, height: 7) }
            }
            .padding(10).background(selected ? accent.opacity(0.13) : .clear, in: RoundedRectangle(cornerRadius: 9))
            .contentShape(Rectangle())
        }.buttonStyle(.plain)
            .help(item.directory.path)
    }

    private var banner: some View {
        HStack {
            VStack(alignment: .leading, spacing: 9) {
                HStack(spacing: 6) {
                    Circle().fill(available ? .green : (server.state == .failed ? .orange : .secondary))
                        .frame(width: 7, height: 7)
                    Text(statusText).font(.caption.weight(.semibold))
                    if dashboard?.status.practice == true {
                        Text("场景测试档").font(.caption.weight(.medium))
                            .padding(.horizontal, 6).background(Color.primary.opacity(0.08), in: Capsule())
                    }
                }
                Text(farm.existing ? farm.name : "新建农场")
                    .font(.system(size: 25, weight: .bold, design: .rounded)).lineLimit(1)
                HStack(spacing: 5) {
                    if let dashboard {
                        Image(systemName: dashboard.seasonIcon).accessibilityHidden(true)
                    }
                    Text(summary).monospacedDigit().lineLimit(1)
                }.font(.callout)
            }.frame(maxWidth: 292, alignment: .leading)
            Spacer()
        }
        .foregroundStyle(Color(hex: scheme == .dark ? 0xF1FAED : 0x163E32))
        .padding(.leading, 22).frame(height: 126)
        .background(Landscape()).clipShape(RoundedRectangle(cornerRadius: 16))
    }

    private var summary: String {
        if server.state == .stopped, let revision = server.finalRevision {
            return "快照 #\(revision) 已保存，可以随时续玩。"
        }
        if let dashboard { return dashboard.date }
        if server.state == .starting { return "正在打开世界并准备监听…" }
        if server.state == .stopping { return "等待存档完成，请勿强制退出。" }
        if server.state == .failed { return "请检查下方提示和最近日志。" }
        if server.state == .unresponsive { return "等待服务端恢复状态更新。" }
        return farm.existing ? "使用原存档继续游戏" : "选择角色人数、钱包和连接方式。"
    }

    private var settings: some View {
        section("农场设置", icon: "leaf") {
            row("本机名称") {
                TextField("仅用于本机识别", text: $session.farm.name).textFieldStyle(.roundedBorder)
                    .frame(width: 230)
            }
            Divider()
            if farm.existing {
                row("存档设置") {
                    if let status = snapshot {
                        Text("\(status.maxPlayers) 个角色位 · \(status.wallet == "shared" ? "共享钱包" : "独立分账")")
                    } else { Text("角色位与钱包将从存档读取").foregroundStyle(.secondary) }
                }
            } else {
                row("角色位") {
                    Picker("角色位", selection: $session.farm.players) {
                        ForEach(Farm.playerRange, id: \.self) { n in Text("\(n) 人").tag(n) }
                    }.labelsHidden().pickerStyle(.menu).frame(width: 230)
                }
                Divider()
                row("钱包") {
                    Picker("钱包", selection: $session.farm.separate) {
                        Text("共享钱包").tag(false)
                        Text("独立分账").tag(true)
                    }.labelsHidden().pickerStyle(.segmented).frame(width: 230)
                }
            }
            Divider()
            folderRow
        }.disabled(server.isActive)
    }

    private var folderRow: some View {
        HStack(spacing: 8) {
            Text("存档目录")
            Spacer()
            Text(farm.directory.lastPathComponent).foregroundStyle(.secondary).lineLimit(1)
                .truncationMode(.middle).help(farm.directory.path).textSelection(.enabled)
            if !server.isActive {
                Button("选择…") { session.chooseFolder(existing: farm.existing) }
            }
            if farm.existing {
                Button { NSWorkspace.shared.open(farm.directory) } label: {
                    Image(systemName: "folder")
                }.help("在访达中打开存档目录")
            }
        }.frame(minHeight: 24)
    }

    @ViewBuilder
    private func running(_ dashboard: FarmDashboard) -> some View {
        let status = dashboard.status
        let address = status.port == 24642 ? status.bind : "\(status.bind):\(status.port)"
        section(status.bind == "127.0.0.1" ? "仅本机" : "局域网", icon: "network") {
            row("联机地址") {
                Text(address).font(.headline.monospaced()).textSelection(.enabled)
                Button("复制地址") { session.copy(address, message: "已复制地址") }
            }
            Text("在原版客户端选择「合作 → 加入局域网游戏」，输入上方完整地址。")
                .font(.callout).foregroundStyle(.secondary)
            if status.bind != "127.0.0.1" {
                lanNotice
            }
            Divider()
            row("已保存版本") {
                Text("#\(String(max(status.savedRevision, server.manualRevision ?? 0)))").monospacedDigit()
                if status.revision > max(status.savedRevision, server.manualRevision ?? 0) { Text("有待保存进度").foregroundStyle(.orange) }
                if let date = server.savedAt {
                    Text(date, format: .dateTime.month().day().hour().minute().second()).foregroundStyle(.secondary)
                }
                Button(server.pendingSave == nil ? "立即保存" : "保存中…") { server.saveNow() }
                    .disabled(!server.canSave)
            }
            if let error = server.manualError {
                Label(error, systemImage: "exclamationmark.triangle").foregroundStyle(.orange)
            } else if let revision = server.manualRevision {
                Label("手动保存已确认 · 快照 #\(String(revision))", systemImage: "checkmark.circle")
                    .font(.callout).foregroundStyle(accent)
            }
        }
        section("在线玩家  \(status.online) / \(status.maxPlayers)", icon: "person.2.fill") {
            PlayerGrid(dashboard: dashboard, accent: accent)
        }
        ConditionsBar(dashboard: dashboard, accent: accent)
        DisclosureGroup("存档详情") {
            VStack(spacing: 8) {
                row("世界标识") { Text(status.worldId).font(.caption.monospaced()).textSelection(.enabled) }
                Divider()
                folderRow
            }.padding(.top, 8)
        }
    }

    private var lanNotice: some View {
        Text("仅限可信的同一子网。没有 Steam 认证，其他玩家可选择任意空闲角色。")
            .font(.callout).foregroundStyle(.orange)
    }

    private var network: some View {
        section("联机", icon: "network") {
            row("连接范围") {
                Picker("连接范围", selection: $session.farm.bind) {
                    Text("仅本机 · 127.0.0.1").tag("127.0.0.1")
                    ForEach(session.interfaces, id: \.self) { address in
                        Text("局域网 · \(address)").tag(address)
                    }
                    if farm.bind != "127.0.0.1" && !session.interfaces.contains(farm.bind) {
                        Text("已离线 · \(farm.bind)").tag(farm.bind)
                    }
                }.labelsHidden().frame(width: 230)
                Button { session.interfaces = Farm.interfaces() } label: { Image(systemName: "arrow.clockwise") }
                    .help("刷新网卡")
            }
            Divider()
            row("UDP 端口") {
                number("UDP 端口", $session.farm.port)
                Button("查找空闲端口") { session.suggestPort() }
                    .help("从 24642 起检查所选地址。启动时会再次检查，不会提前占用端口。")
            }
            if let port = Int(farm.port), port != 24642, (1...65535).contains(port) {
                Text("加入时请在 IP 后加上英文冒号和端口，例如 \(farm.bind):\(String(port))。")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Divider()
            DisclosureGroup("高级设置", isExpanded: $advanced) {
                VStack(alignment: .leading, spacing: 10) {
                    row("自动保存检查间隔") { number("秒", $session.farm.autosave); Text("秒") }
                    if !farm.existing {
                        Toggle("场景测试预设", isOn: $session.farm.practice)
                        if farm.practice {
                            Text("春 2 日 12:30，镇上出生，\(farm.separate ? "每人" : "全队") 100g。仅用于场景测试。")
                                .font(.callout).foregroundStyle(.secondary)
                        }
                    }
                }.padding(.top, 8)
            }
            if farm.bind != "127.0.0.1" {
                lanNotice
            }
        }
    }

    private func number(_ label: String, _ value: Binding<String>) -> some View {
        TextField(label, text: value).textFieldStyle(.roundedBorder).multilineTextAlignment(.trailing).frame(width: 92)
    }

    private var logPanel: some View {
        DisclosureGroup("最近日志", isExpanded: $showLogs) {
            Text(server.logs.isEmpty ? "启动后显示服务端日志。" : server.logs.suffix(24).joined(separator: "\n"))
                .font(.system(size: 11, design: .monospaced)).textSelection(.enabled)
                .frame(maxWidth: .infinity, alignment: .leading).padding(12)
                .background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 8))
        }.foregroundStyle(.secondary).padding(.bottom, 6)
    }

    private var footer: some View {
        HStack(spacing: 14) {
            Button { session.launch(copyOnly: true) } label: { Label("复制启动命令", systemImage: "terminal") }
                .disabled(server.state == .starting || server.state == .stopping)
            if let text = session.feedback { Text(text).foregroundStyle(accent) }
            Spacer()
            if server.isActive {
                Button(server.state == .stopping ? "正在保存…" : "安全停服", role: .destructive) {
                    if server.state == .unresponsive || (dashboard?.status.online ?? 0) > 0 {
                        confirmStop = true
                    } else { server.stop() }
                }.controlSize(.large).disabled(server.state == .stopping)
            } else {
                Button { session.launch() } label: {
                    Label(farm.existing ? "启动农场" : "创建并启动", systemImage: "play.fill").frame(minWidth: 110)
                }.buttonStyle(.borderedProminent).tint(Color(hex: 0x216F56)).controlSize(.large)
            }
        }.frame(height: 66).padding(.horizontal, 26)
    }

    private func row<Content: View>(_ title: String, @ViewBuilder content: () -> Content) -> some View {
        HStack(spacing: 10) { Text(title); Spacer(); content() }.frame(minHeight: 24)
    }

    private func section<Content: View>(_ title: String, icon: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            Label(title, systemImage: icon).font(.headline).foregroundStyle(accent)
            content()
        }
        .padding(16).frame(maxWidth: .infinity, alignment: .leading)
        .background(Color(nsColor: .controlBackgroundColor), in: RoundedRectangle(cornerRadius: 12))
        .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(Color.primary.opacity(0.08)))
    }
}
