import Darwin
import XCTest
@testable import ValleyManager

final class FarmPortTests: XCTestCase {
    private let local = "127.0.0.1"

    // Own a real socket without setting SO_REUSEADDR or sending any packets.
    private func holdingPort(at bind: String, port: Int = 0, check: (Int) throws -> Void) throws {
        let fd = socket(AF_INET, SOCK_DGRAM, 0)
        guard fd >= 0 else { return XCTFail("socket failed: \(errno)") }
        defer { close(fd) }

        var address = sockaddr_in()
        var size = socklen_t(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_len = UInt8(size)
        address.sin_port = UInt16(port).bigEndian
        XCTAssertEqual(inet_pton(AF_INET, bind, &address.sin_addr), 1)
        let result = withUnsafeMutablePointer(to: &address) { pointer in
            pointer.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                guard Darwin.bind(fd, $0, size) == 0 else { return errno }
                return getsockname(fd, $0, &size) == 0 ? 0 : errno
            }
        }
        guard result == 0 else { return XCTFail("binding test socket failed: \(result)") }
        try check(Int(UInt16(bigEndian: address.sin_port)))
    }

    func testSuggestionSkipsBothBusyAndReservedPortsWithoutHoldingThem() throws {
        let first = try FarmPort.suggest(bind: local)
        XCTAssertGreaterThanOrEqual(first, 24642)
        for candidate in 24642..<first {
            XCTAssertThrowsError(try FarmPort.validate(candidate, bind: local))
        }
        try holdingPort(at: local, port: first) { _ in
            let second = try FarmPort.suggest(bind: local)
            XCTAssertGreaterThan(second, first)
            let third = try FarmPort.suggest(bind: local, excluding: [second])
            XCTAssertGreaterThan(third, second)
            XCTAssertThrowsError(try FarmPort.validate(second, bind: local, excluding: [second]))
            try FarmPort.validate(second, bind: local)
            try holdingPort(at: local, port: second) { XCTAssertEqual($0, second) }
        }
        XCTAssertEqual(try FarmPort.suggest(bind: local), first)
    }

    func testLocalAndWildcardListenersBlockOnlyUntilReleased() throws {
        for listener in [local, "0.0.0.0"] {
            var releasedPort = 0
            try holdingPort(at: listener) { port in
                releasedPort = port
                XCTAssertThrowsError(try FarmPort.validate(port, bind: local)) { error in
                    XCTAssertTrue(error is Farm.Problem)
                    XCTAssertTrue(error.localizedDescription.contains(String(port)))
                    XCTAssertTrue(error.localizedDescription.contains("占用"))
                }
            }
            try FarmPort.validate(releasedPort, bind: local)
        }
    }

    func testPortRangeAndInvalidInterfacesAreNotReportedAsBusy() throws {
        for port in [Int.min, 0, 65536, Int.max] {
            XCTAssertThrowsError(try FarmPort.validate(port, bind: local))
        }
        for invalid in ["", "localhost", "0.0.0.0", "::1", "127.0.0.1\0x", "239.1.2.3"] {
            XCTAssertThrowsError(try FarmPort.suggest(bind: invalid)) { error in
                XCTAssertTrue(error is Farm.Problem)
                XCTAssertFalse(error.localizedDescription.contains("占用"))
            }
            XCTAssertThrowsError(try FarmPort.validate(24642, bind: invalid))
        }
    }
}
