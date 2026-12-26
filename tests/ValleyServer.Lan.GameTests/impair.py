"""Optional, loopback-only UDP faults for the headless LAN regression suite."""
from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack, contextmanager
import heapq
import itertools
import json
import select
import socket
import threading
import time


def _endpoint(stack):
    sock = stack.enter_context(socket.socket(socket.AF_INET, socket.SOCK_DGRAM))
    sock.bind(("127.0.0.1", 0))
    return sock


def _forward(front, server_port, stop, results, max_peers):
    # Keep an independent source port per player. Decisions depend only on
    # datagram ordinal within each player/direction, never on packet contents.
    pending = []
    sequence = itertools.count()
    back = {}
    routes = {}
    with ExitStack() as stack:
        while True:
            now = time.monotonic()
            while pending and pending[0][0] <= now:
                _, _, sock, destination, data, stats, duplicate = heapq.heappop(pending)
                sock.sendto(data, destination)
                stats["duplicates" if duplicate else "forwarded"] += 1
            timeout = max(0, min(0.03, pending[0][0] - now)) if pending else 0.03
            if stop.is_set():
                if not pending:
                    return
                time.sleep(timeout)
                continue
            readable, _, _ = select.select([front, *routes], [], [], timeout)
            for source in readable:
                data, sender = source.recvfrom(65535)
                if source is front:
                    if sender[0] != "127.0.0.1":
                        continue
                    if sender not in back:
                        if len(back) >= max_peers:
                            raise RuntimeError(f"More than {max_peers} loopback client endpoints")
                        upstream = _endpoint(stack)
                        peer = {d: dict(received=0, dropped=0, forwarded=0, duplicates=0, delayed=0)
                                for d in ("up", "down")}
                        results.append(peer)
                        routes[upstream] = sender, peer["down"]
                        back[sender] = upstream, peer["up"]
                    sock, stats = back[sender]
                    destination = ("127.0.0.1", server_port)
                else:
                    if sender != ("127.0.0.1", server_port):
                        continue
                    sock = front
                    destination, stats = routes[source]
                stats["received"] += 1
                n = stats["received"]
                if n % 31 == 13:
                    stats["dropped"] += 1
                    continue
                due = time.monotonic() + 0.012
                if n % 17 == 7:
                    stats["delayed"] += 1
                    due += 0.026
                for duplicate in range(2 if n % 23 == 11 else 1):
                    heapq.heappush(pending, (due + 0.003 * duplicate, next(sequence),
                                             sock, destination, data, stats, duplicate))


@contextmanager
def impaired_link(port, log, *, max_peers=4):
    """Give the clients a private local port. No changes to host networking."""
    # Capacity exercises up to eight slots with one losing claim, a full
    # farm refusal and a fresh port for the reconnect. Count ports, not slots.
    if not 1 <= max_peers <= 11:
        raise ValueError("Expected 1..11 client endpoints")
    stop = threading.Event()
    results = []
    with ExitStack() as stack:
        front = _endpoint(stack)
        pool = stack.enter_context(ThreadPoolExecutor(max_workers=1))
        worker = pool.submit(_forward, front, int(port), stop, results, max_peers)
        try:
            yield str(front.getsockname()[1])
        finally:
            stop.set()
            try:
                worker.result()
            finally:
                log.write_text(json.dumps(results, indent=2) + "\n")
    counts = [stats for peer in results for stats in peer.values()]
    if not counts or any(not s["forwarded"] or s["received"] != s["forwarded"] + s["dropped"] for s in counts):
        raise RuntimeError(f"Expected traffic in both directions for each player. See {log}")
    totals = {key: sum(s[key] for s in counts) for key in ("dropped", "duplicates", "delayed")}
    if not all(totals.values()):
        raise RuntimeError(f"Too few datagrams to exercise all impairments. See {log}")
    print(f"Loopback faults across {len(results)} peers: {totals}", flush=True)
