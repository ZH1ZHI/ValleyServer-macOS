"""Sample only the macOS LAN child, excluding the clients and test harness."""
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import json
import statistics
import subprocess
import threading
import time


def summarize(samples, cpu_seconds, elapsed, players):
    rss = [size for _, size, online in samples if online == players]
    metrics = dict(cpu_one_core_percent=round(100 * cpu_seconds / elapsed, 2),
                   online_samples=len(rss), online_peak_rss_bytes=max(rss, default=None))
    if len(rss) >= 9:
        window = len(rss) // 3
        metrics.update(first_median_rss_bytes=statistics.median(rss[:window]),
                       last_median_rss_bytes=statistics.median(rss[-window:]))
    return metrics


def _measure(stop, pid, log, start, output):
    online = None
    with log.open() as server, (output / "samples.jsonl").open("x") as evidence:
        while not stop.wait(5):
            # Read complete status lines only, retaining a partial final line.
            while True:
                position = server.tell()
                line = server.readline()
                if not line.endswith("\n"):
                    server.seek(position)
                    break
                if line.startswith("@valley "):
                    heartbeat = json.loads(line[len("@valley "):])
                    if heartbeat["event"] == "status":
                        online = heartbeat["online"]
            kib = subprocess.check_output(["/bin/ps", "-p", str(pid), "-o", "rss="], timeout=5, text=True)
            sample = [round(time.monotonic() - start, 3), int(kib) * 1024, online]
            print(json.dumps(sample), file=evidence, flush=True)


@contextmanager
def measure(host, output, start):
    stop = threading.Event()
    with ThreadPoolExecutor(max_workers=1) as pool:
        worker = pool.submit(_measure, stop, host.pid, output / "server.log", start, output)
        try:
            yield
        finally:
            stop.set()
            worker.result()


def write_summary(output, players):
    usage = json.loads((output / "usage.json").read_text())
    samples = [json.loads(line) for line in (output / "samples.jsonl").read_text().splitlines()]
    metrics = summarize(samples, usage["user_seconds"] + usage["system_seconds"], usage["elapsed_seconds"], players)
    (output / "summary.json").write_text(json.dumps(metrics, indent=2) + "\n")
    if not metrics["online_samples"]:
        raise RuntimeError("No full-roster RSS samples. Increase the number of days or the pacing interval.")
    print("Host usage:", metrics, flush=True)
