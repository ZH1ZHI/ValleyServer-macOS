"""Exercise the loopback transport independently of the game and .NET runtime."""
from collections import Counter
from contextlib import ExitStack
import json
from pathlib import Path
import socket
import tempfile
import unittest

from impair import impaired_link


class ImpairedLinkTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.log = Path(tmp.name) / "network.json"
        self.sockets = ExitStack()
        self.addCleanup(self.sockets.close)
        self.server = self.endpoint()

    def endpoint(self):
        sock = self.sockets.enter_context(socket.socket(socket.AF_INET, socket.SOCK_DGRAM))
        sock.bind(("127.0.0.1", 0))
        sock.settimeout(5)
        return sock

    def test_four_peers_independent_faults_and_routing(self):
        # The 13th datagram should be lost. The 11th and 34th should arrive twice.
        # Datagram order is intentionally not part of the assertions.
        expected = Counter([n for n in range(1, 35) if n != 13] + [11, 34])
        size = sum(expected.values())
        clients = [self.endpoint() for _ in range(4)]
        with impaired_link(self.server.getsockname()[1], self.log) as port:
            relay = ("127.0.0.1", int(port))
            for i, client in enumerate(clients):
                for n in range(1, 35):
                    client.sendto(bytes([i, n]), relay)
            addresses = {}
            received = [Counter() for _ in clients]
            for _ in range(size * len(clients)):
                (i, n), addr = self.server.recvfrom(32)
                self.assertEqual(addresses.setdefault(i, addr), addr)
                received[i][n] += 1
            self.assertEqual(len(set(addresses.values())), len(clients))
            self.assertEqual(received, [expected] * len(clients))

            for i, addr in addresses.items():
                for n in range(1, 35):
                    self.server.sendto(bytes([i, n]), addr)
            for i, client in enumerate(clients):
                replies = Counter()
                for _ in range(size):
                    (peer, n), addr = client.recvfrom(32)
                    self.assertEqual((peer, addr), (i, relay))
                    replies[n] += 1
                self.assertEqual(replies, expected)
        stats = dict(received=34, dropped=1, duplicates=2, forwarded=33, delayed=2)
        self.assertEqual(json.loads(self.log.read_text()), [{"up": stats, "down": stats}] * 4)

    def test_capacity_relay_keeps_each_new_source_port(self):
        # Eight players, a contender, a refused join and a reconnect.
        with impaired_link(self.server.getsockname()[1], self.log, max_peers=11) as port:
            relay = ("127.0.0.1", int(port))
            clients = [self.endpoint() for _ in range(11)]
            for i, client in enumerate(clients):
                client.sendto(bytes([i]), relay)
            addresses = set()
            for _ in clients:
                packet, addr = self.server.recvfrom(32)
                addresses.add(addr)
                self.server.sendto(packet, addr)
            self.assertEqual(len(addresses), 11)
            for i, client in enumerate(clients):
                self.assertEqual(client.recvfrom(32), (bytes([i]), relay))
            for _ in range(12):
                clients[0].sendto(b"more", relay)
            for _ in range(12):  # includes one duplicate and one loss
                self.server.recvfrom(32)
        self.assertEqual(len(json.loads(self.log.read_text())), 11)

    def test_relay_limit_remains_bounded(self):
        for invalid in (0, 12):
            with self.assertRaises(ValueError):
                with impaired_link(self.server.getsockname()[1], self.log, max_peers=invalid):
                    self.fail("invalid limit accepted")

    def test_failure_closes_link_and_preserves_log(self):
        with self.assertRaisesRegex(RuntimeError, "client failed"):
            with impaired_link(self.server.getsockname()[1], self.log) as port:
                raise RuntimeError("client failed")
        self.assertEqual(json.loads(self.log.read_text()), [])
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as available:
            available.bind(("127.0.0.1", int(port)))

    def test_empty_capture_is_not_a_pass(self):
        with self.assertRaisesRegex(RuntimeError, "Expected traffic"):
            with impaired_link(self.server.getsockname()[1], self.log):
                pass


if __name__ == "__main__":
    unittest.main()
