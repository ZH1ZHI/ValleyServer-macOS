"""Summarize SampleUsage.c counters. Only CSV basenames are printed."""
import argparse
import csv
import math
from pathlib import Path
from statistics import mean
import sys


def read(path):
    with path.open(newline="", encoding="utf-8") as stream:
        rows = [{key: float(value) for key, value in row.items()} for row in csv.DictReader(stream)]
    if len(rows) < 2:
        raise ValueError(f"{path.name}: expected at least two readings")
    for i, row in enumerate(rows):
        if not all(math.isfinite(x) and x >= 0 for x in row.values()) or abs(row["elapsed_s"] - i) > 0.5:
            raise ValueError(f"{path.name}: invalid reading or sampling gap at {i}")
    return rows


def summarize(rows):
    wall = rows[-1]["elapsed_s"] - rows[0]["elapsed_s"]
    intervals = []
    for a, b in zip(rows, rows[1:]):
        dt = b["elapsed_s"] - a["elapsed_s"]
        delta = [b[key] - a[key] for key in ("host_cpu_s", "manager_cpu_s")]
        if dt <= 0 or min(delta) < 0:
            raise ValueError("Counters must increase monotonically")
        intervals.append(100 * sum(delta) / dt)

    def cpu(role):
        key = role + "_cpu_s"
        return 100 * (rows[-1][key] - rows[0][key]) / wall

    def memory(field):
        return [r[field] / 2**20 for r in rows[1:]]

    host = memory("host_footprint_bytes")
    manager = memory("manager_footprint_bytes")
    total = [a + b for a, b in zip(host, manager)]
    rss = [a + b for a, b in zip(memory("host_rss_bytes"), memory("manager_rss_bytes"))]
    return (
        wall, cpu("host"), cpu("manager"), cpu("host") + cpu("manager"),
        sorted(intervals)[math.ceil(0.95 * len(intervals)) - 1],
        mean(host), mean(manager), mean(total), max(total), mean(rss),
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("files", nargs="+", type=Path)
    parser.add_argument("--block", type=int, default=0, help="split into complete N-second windows")
    args = parser.parse_args()
    out = csv.writer(sys.stdout, lineterminator="\n")
    out.writerow(("run", "start_s", "wall_s", "host_cpu_pct", "manager_cpu_pct", "cpu_pct",
                  "cpu_1s_p95_pct", "host_mib", "manager_mib", "footprint_mib", "peak_mib", "rss_mib"))
    for path in args.files:
        rows = read(path)
        n = args.block or len(rows) - 1
        if n < 1 or (len(rows) - 1) % n:
            parser.error(f"{path.name}: block must divide the number of intervals")
        for offset in range(0, len(rows) - 1, n):
            result = summarize(rows[offset:offset+n+1])
            out.writerow((path.stem, offset, *(f"{value:.3f}" for value in result)))


if __name__ == "__main__":
    main()
