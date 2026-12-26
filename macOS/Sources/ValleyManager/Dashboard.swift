import SwiftUI

/// Treat a last-known snapshot as historical when its heartbeat is lost.
struct FarmDashboard {
    let status: ServerStatus

    init?(_ status: ServerStatus?, state: ServerState) {
        guard state == .running, let status else { return nil }
        self.status = status
    }

    var date: String {
        let season = MenuSummary.seasonName(status.season) ?? "—"
        let clock = String(format: "%02d:%02d", status.time / 100, status.time % 100)
        return "第 \(status.year) 年 · \(season) \(status.day) 日  \(clock)"
    }

    var seasonIcon: String {
        switch status.season {
        case 0: return "leaf.fill"
        case 1: return "sun.max.fill"
        case 2: return "leaf"
        case 3: return "snowflake"
        default: return "calendar"
        }
    }

    enum Weather: String {
        case sunny, rain, storm, wind, snow, unknown
        var title: String {
            switch self {
            case .sunny: return "晴朗"
            case .rain: return "下雨"
            case .storm: return "雷雨"
            case .wind: return "有风"
            case .snow: return "小雪"
            case .unknown: return "—"
            }
        }
        var icon: String {
            switch self {
            case .sunny: return "sun.max.fill"
            case .rain: return "cloud.rain.fill"
            case .storm: return "cloud.bolt.rain.fill"
            case .wind: return "wind"
            case .snow: return "cloud.snow.fill"
            case .unknown: return "cloud"
            }
        }
    }

    var weather: Weather { Weather(rawValue: status.weather ?? "") ?? .unknown }
    var forecast: Weather { Weather(rawValue: status.forecast ?? "") ?? .unknown }
    var luck: String { status.luck.map { String(format: "%+.3f", $0) } ?? "—" }
    var wallet: String {
        switch status.wallet {
        case "separate": return "独立分账"
        case "shared": return status.sharedGold.map { "\($0)g" } ?? "—"
        default: return "—"
        }
    }

    struct Slot {
        let number: Int
        let name: String
        let online: Bool?
        let place: String
        let balance: String?
    }

    private static let places = [
        "Farm": "农场", "Cabin": "小屋", "BusStop": "巴士站", "Town": "城镇",
        "Forest": "森林", "Backwoods": "偏远森林", "Mountain": "山区", "Beach": "海滩",
        "Railroad": "铁路", "SeedShop": "杂货店", "Saloon": "酒吧", "BoatTunnel": "船坞",
        "FishShop": "鱼店", "Hospital": "诊所", "AnimalShop": "牧场", "Blacksmith": "铁匠铺",
        "ScienceHouse": "木匠店", "SamHouse": "山姆家", "HaleyHouse": "海莉家",
        "CommunityCenter": "社区中心", "WizardHouse": "法师塔", "Woods": "秘密森林",
        "Mine": "矿井入口", "UndergroundMine1": "矿井 1 层", "UndergroundMine2": "矿井 2 层",
        "Desert": "沙漠", "IslandSouth": "姜岛南部"
    ]

    var slots: [Slot] {
        (0..<min(max(status.maxPlayers, 0), Farm.playerRange.upperBound)).map { index in
            let number = index + 1
            guard let player = status.players?.first(where: { $0.slot == number }) else {
                return Slot(number: number, name: "角色位 \(number)", online: nil, place: "暂无状态", balance: nil)
            }
            let location = player.location.flatMap { Self.places[$0] ?? $0 } ?? "场景未知"
            let name = player.name.trimmingCharacters(in: .whitespacesAndNewlines)
            let balance = status.wallet == "separate" ? player.gold.map { "\($0)g" } : nil
            return Slot(number: number, name: name.isEmpty ? "角色位 \(number)" : name, online: player.online,
                        place: player.online ? location : "离线", balance: balance)
        }
    }
}

struct ConditionsBar: View {
    let dashboard: FarmDashboard
    let accent: Color

    var body: some View {
        HStack(spacing: 8) {
            metric("今日天气", dashboard.weather.title, dashboard.weather.icon)
            Divider()
            metric("明日预报", dashboard.forecast.title, dashboard.forecast.icon)
            Divider()
            metric("每日运气", dashboard.luck, "sparkles")
            Divider()
            metric(dashboard.status.wallet == "shared" ? "共享钱包" : "钱包", dashboard.wallet, "banknote")
        }
        .fixedSize(horizontal: false, vertical: true)
        .padding(.vertical, 12)
        .background(accent.opacity(0.07), in: RoundedRectangle(cornerRadius: 12))
    }

    private func metric(_ title: String, _ value: String, _ symbol: String) -> some View {
        VStack(spacing: 5) {
            Text(title).font(.caption).foregroundStyle(.secondary)
            HStack(spacing: 5) {
                Image(systemName: symbol).foregroundStyle(accent)
                Text(value).font(.headline.monospacedDigit()).lineLimit(1).minimumScaleFactor(0.72).help(value)
            }
        }
        .frame(maxWidth: .infinity)
        .accessibilityElement(children: .combine)
    }
}

struct PlayerGrid: View {
    let dashboard: FarmDashboard
    let accent: Color

    var body: some View {
        LazyVGrid(columns: [GridItem(.flexible()), GridItem(.flexible())], spacing: 7) {
            ForEach(dashboard.slots, id: \.number) { slot in
                HStack(spacing: 8) {
                    Text("P\(slot.number)")
                        .font(.system(.caption, design: .rounded).bold())
                        .foregroundStyle(slot.online == true ? accent : .secondary)
                        .frame(width: 28, height: 28)
                        .background(accent.opacity(0.09), in: Circle())
                    VStack(alignment: .leading, spacing: 2) {
                        Text(slot.name).fontWeight(.medium).lineLimit(1).help(slot.name)
                        Text(slot.online == true ? "在线 · \(slot.place)" : slot.place)
                            .font(.caption).foregroundStyle(slot.online == true ? accent : .secondary)
                            .lineLimit(1).help(slot.place)
                    }
                    Spacer(minLength: 0)
                    if let gold = slot.balance {
                        Text(gold).font(.callout.monospacedDigit()).lineLimit(1).layoutPriority(1)
                    }
                }
                .padding(.vertical, 6).padding(.horizontal, 10)
                .background(slot.online == true ? accent.opacity(0.08) : Color.primary.opacity(0.035),
                            in: RoundedRectangle(cornerRadius: 8))
                .accessibilityElement(children: .combine)
            }
        }
    }
}
