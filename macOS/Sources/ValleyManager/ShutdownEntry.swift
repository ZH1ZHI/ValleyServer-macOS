import Foundation

/// The fields shown at confirmation and the last verified outcome of this batch.
/// A subsequent launch must not overwrite an earlier receipt or error.
struct ShutdownEntry: Identifiable, Equatable {
    enum Outcome: Equatable {
        case waiting, saved(Int), failed(String), unresponsive
    }

    let id: UUID
    let name: String
    let port: String
    let online: Int?
    var outcome: Outcome = .waiting

    var occupancy: String { online.map { "\($0) 人在线" } ?? "人数待确认" }
    var detail: String { "UDP \(port) · \(occupancy)" }

    mutating func update(state: ServerState, revision: Int?, error: String?) {
        guard outcome == .waiting || outcome == .unresponsive else { return }
        switch state {
        case .stopped:
            if let revision { outcome = .saved(revision) }
            else { outcome = .failed("未确认最终存档，请检查日志。") }
        case .failed:
            outcome = .failed(error ?? "服务端异常退出，请检查日志。")
        case .unresponsive: outcome = .unresponsive
        case .stopping: outcome = .waiting
        default: break
        }
    }
}

enum ShutdownPanel { case confirm, results }
