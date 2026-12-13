"""Check a temporary, empty local farm. Only event counts and timing are printed."""
import argparse
import hashlib
import json
from pathlib import Path
import queue
import socket
import subprocess
import tempfile
import threading
import time


def committed(root):
    entry = json.loads((root / "current.json").read_bytes())["Current"]
    file = root / entry["File"]
    if file.parent != root or not file.name.startswith("snapshot-"):
        raise ValueError("Invalid snapshot reference")
    raw = file.read_bytes()
    if hashlib.sha256(raw).hexdigest().upper() != entry["Sha256"]:
        raise ValueError("Snapshot checksum mismatch")
    world = json.loads(raw)
    return (world["WorldId"], world["Revision"], world["Calendar"])


def monitor(child, root, duration):
    lines = queue.Queue()

    def reader():
        for line in child.stdout:
            if line.startswith("@valley "):
                lines.put((time.monotonic(), line[8:]))
        lines.put(None)

    threading.Thread(target=reader, daemon=True).start()
    count = 0
    longest = 0.0
    stopping = False
    while True:
        try:
            item = lines.get(timeout=15 if stopping or count == 0 else 5)
        except queue.Empty:
            raise TimeoutError("Missing heartbeat or shutdown receipt") from None
        if item is None:
            raise RuntimeError("Host exited before confirming its final save")
        now, payload = item
        row = json.loads(payload)
        kind = row["event"]
        if kind == "saved" and stopping:
            if child.wait(timeout=15) or row["revision"] != initial[1] or committed(root) != initial:
                raise RuntimeError("Unexpected shutdown result or changed world")
            print(f"PASS {last-start:.3f}s, {count-1} heartbeats, max gap {longest:.3f}s")
            return
        if kind != ("ready" if count == 0 else "status"):
            raise RuntimeError(f"Unexpected host event: {kind}")
        if count == 0:
            start = last = now
            initial = committed(root)
            print(f"Ready, server PID {child.pid}", flush=True)
        if (row["worldId"], row["revision"], row["online"], row["day"], row["time"], row["maxPlayers"]) != (
                initial[0], initial[1], 0, 1, 600, 2):
            raise RuntimeError("Empty world advanced or changed")
        longest = max(longest, now - last)
        last = now
        count += 1
        if not stopping and now - start >= duration:
            stopping = True
            child.terminate()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("executable", type=Path)
    parser.add_argument("--seconds", type=int, default=1800)
    args = parser.parse_args()
    if args.seconds < 1:
        parser.error("Duration must be positive")
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
        probe.bind(("127.0.0.1", 0))
        port = probe.getsockname()[1]
    with tempfile.TemporaryDirectory(prefix="valley-idle-") as directory:
        with subprocess.Popen(
            [args.executable.resolve(), "--bind", "127.0.0.1", "--port", str(port),
             "--data", directory, "--status-json"],
            stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, text=True, encoding="utf-8",
        ) as child:
            try:
                monitor(child, Path(directory), args.seconds)
            finally:
                if child.poll() is None:
                    child.terminate()
                    try:
                        child.wait(timeout=15)
                    except subprocess.TimeoutExpired:
                        child.kill()


if __name__ == "__main__":
    main()
