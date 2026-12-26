import Foundation

/// The host owns all validation and writes. Never edit save JSON in the app.
enum FarmExpansion {
    struct Plan: Equatable {
        let world: UUID
        let revision, capacity: Int
        var target: Int? { capacity == 2 || capacity == 4 ? capacity * 2 : nil }
    }

    private struct Report: Decodable {
        struct Player: Decodable { let Id: Int }
        let WorldId: UUID
        let Revision: Int
        let Players: [Player]
    }

    private struct Receipt: Decodable {
        let WorldId: UUID
        let Revision, Previous, Capacity: Int
        let Backup: String
    }

    static func inspect(_ directory: URL, executable: URL) throws -> Plan {
        let report: Report = try read(directory, executable, ["--farm-report"])
        return Plan(world: report.WorldId, revision: report.Revision, capacity: report.Players.count)
    }

    static func expand(_ plan: Plan, in directory: URL, executable: URL) throws -> URL {
        guard let target = plan.target else { throw Farm.Problem("仅支持从 2 人扩到 4 人，再扩到 8 人。") }
        let result: Receipt = try read(directory, executable, [
            "--expand-players", String(target), "--expect-world", plan.world.uuidString
        ])
        let backup = URL(fileURLWithPath: result.Backup, isDirectory: true)
        guard result.WorldId == plan.world, result.Previous == plan.capacity,
              result.Capacity == target, result.Revision > plan.revision,
              backup.lastPathComponent.hasPrefix("ValleyBackup-"),
              backup.deletingLastPathComponent().resolvingSymlinksInPath().path ==
                directory.resolvingSymlinksInPath().deletingLastPathComponent().path,
              FileManager.default.fileExists(atPath: backup.appendingPathComponent("current.json").path)
        else { throw Farm.Problem("无法核对扩容结果，请检查存档和旁边的 ValleyBackup 目录后再操作。") }
        return backup
    }

    private static func read<T: Decodable>(_ source: URL, _ executable: URL, _ arguments: [String]) throws -> T {
        let path = try FarmDirectory.validate(source, active: [])
        let task = Process(), output = Pipe()
        task.executableURL = executable
        task.arguments = arguments + ["--data", path.path]
        task.standardInput = FileHandle.nullDevice
        task.standardOutput = output
        task.standardError = output
        try task.run()
        let bytes = output.fileHandleForReading.readDataToEndOfFile()
        task.waitUntilExit()
        guard task.terminationReason == .exit && task.terminationStatus == 0 else {
            let detail = String(decoding: bytes.prefix(800), as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
            throw Farm.Problem("请确认已停服、存档完整且床位无遮挡。\n\(detail)")
        }
        guard let value = try? JSONDecoder().decode(T.self, from: bytes) else {
            throw Farm.Problem("无法读取服务端结果。请重新检查存档，避免重复操作。")
        }
        return value
    }
}
