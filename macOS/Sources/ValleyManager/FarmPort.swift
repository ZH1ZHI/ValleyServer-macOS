import Darwin
import Foundation

enum FarmPort {
    static func suggest(bind: String, excluding: Set<Int> = []) throws -> Int {
        let local = try address(bind)
        // Bound the number of synchronous socket checks even on a busy machine.
        let candidates = (24642...65535).lazy.filter { !excluding.contains($0) }.prefix(256)
        for port in candidates {
            if try available(port, on: local) { return port }
        }
        throw Farm.Problem("未找到可用的建议端口，请手动填写 UDP 端口。")
    }

    static func validate(_ port: Int, bind: String, excluding: Set<Int> = []) throws {
        guard (1...65535).contains(port) else {
            throw Farm.Problem("UDP 端口应在 1 至 65535 之间。")
        }
        let local = try address(bind)
        guard !excluding.contains(port), try available(port, on: local) else {
            throw Farm.Problem("UDP \(port) 已被占用。请点「查找空闲端口」或手动换端口后重试。")
        }
    }

    private static func address(_ bind: String) throws -> in_addr {
        var local = in_addr()
        guard bind == "127.0.0.1" || Farm.interfaces().contains(bind),
              inet_pton(AF_INET, bind, &local) == 1 else {
            throw Farm.Problem("所选地址不可用，请刷新网卡或切换到仅本机。")
        }
        return local
    }

    // This is advisory. Release the socket before the real host tries to bind.
    private static func available(_ port: Int, on local: in_addr) throws -> Bool {
        let fd = socket(AF_INET, SOCK_DGRAM, 0)
        guard fd >= 0 else { throw failure(errno, port: port) }
        defer { close(fd) }

        var target = sockaddr_in()
        target.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        target.sin_family = sa_family_t(AF_INET)
        target.sin_addr = local
        target.sin_port = UInt16(port).bigEndian
        let size = socklen_t(target.sin_len)
        let code = withUnsafeMutablePointer(to: &target) { pointer in
            pointer.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.bind(fd, $0, size) == 0 ? 0 : errno
            }
        }
        switch code {
        case 0: return true
        case EADDRINUSE: return false
        default: throw failure(code, port: port)
        }
    }

    private static func failure(_ code: Int32, port: Int) -> Farm.Problem {
        switch code {
        case EADDRNOTAVAIL, ENETDOWN:
            return Farm.Problem("所选地址不可用，请刷新网卡或切换到仅本机。")
        case EPERM, EACCES:
            return Farm.Problem("没有权限监听 UDP \(port)。请检查网络权限或选择其他端口。")
        default:
            return Farm.Problem("无法检查 UDP \(port)（系统错误 \(code)），请稍后重试。")
        }
    }
}
