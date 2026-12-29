#!/usr/bin/env python3
"""Check a local macOS release with a fresh farm, full roster and reverse rejoin."""
import argparse
from contextlib import nullcontext
import json
import os
from pathlib import Path
import re
import signal
import socket
import subprocess
import tempfile
import time
from types import SimpleNamespace

from capacity import protocol
from host_usage import measure, write_summary
from farm_snapshot import check, read_snapshot
from impair import impaired_link
from run import DEFAULT_GAME, client_environment, stage, wait_for


def verify_farm(current, players, days, previous=None):
    def homes(farm):
        return {p["Id"]: p["HomeLocationId"] for p in farm["Players"]}

    check(len(current["Players"]) == players and set(homes(current)) == set(range(1, players + 1)),
          "Unexpected roster")
    check(current["Calendar"]["DayId"] == days + 1, "Unexpected day")
    if previous is None:
        return
    check(previous["WorldId"] == current["WorldId"] and previous["Revision"] < current["Revision"],
          "Restart changed world or lost a revision")
    check(homes(previous) == homes(current), "A farmhand changed homes")
    for field in ("Wallet", "Entities", "ItemFlows", "Bonds", "Orders", "Shipping", "Community"):
        check(current[field] == previous[field], f"{field} changed across restart")


def all_closed(text):
    opened = set(re.findall(r"^Lobby (\S+) opened,", text, re.MULTILINE))
    closed = set(re.findall(r"^Lobby (\S+) closed$", text, re.MULTILINE))
    return bool(opened) and opened == closed


def released_clock(log, world_id, players):
    # Ignore a partial line while the host is writing. The startup zero must
    # never count as proof that an occupied farm released any roles.
    complete = log[:log.rfind("\n") + 1]
    full = False
    last = None
    for line in complete.splitlines():
        if not line.startswith("@valley "):
            continue
        row = json.loads(line[len("@valley "):])
        if row["event"] == "status":
            check(row["worldId"] == world_id and row["maxPlayers"] == players, "Unexpected host heartbeat")
            full |= row["online"] == players
            last = row
    if full and last["online"] == 0 and all_closed(complete):
        return last["time"]
    return None


def lose_clients(args, work, output, port, previous):
    env = dict(client_environment(work), TEST_SERVER="127.0.0.1", CAPACITY=str(args.players),
               ENTRY_CLOCK=str(previous["Calendar"]["TimeOfDay"]))
    log = output / "interrupted.log"
    # One child owns all client sockets. End it before the normal Disconnect
    # path to test the real server timeout without changing host networking.
    with log.open("w") as stream:
        client = subprocess.Popen(["./runner", "./libhostfxr.dylib", "./client.dll", str(port),
                                   "capacity-resume", str(args.days)], cwd=work, env=env,
                                  stdout=stream, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
    try:
        wait_for(client, log, f"CHECK {args.players}/{args.players} active, extra connection denied", 90)
    finally:
        if client.poll() is None:
            client.kill()
        client.wait()
    check(client.returncode == -signal.SIGKILL, "Client exited before the abrupt disconnect")
    (work / "home").rename(work / "interrupted-home")
    start = time.monotonic()
    while time.monotonic() - start < 60:
        clock = released_clock((output / "server.log").read_text(), previous["WorldId"], args.players)
        if clock is not None:
            print(f"PASS {args.players} lost sockets released in {time.monotonic() - start:.1f}s", flush=True)
            return clock
        time.sleep(0.2)
    raise RuntimeError(f"Host did not release all disconnected roles. See {output}")


def shutdown(host, output, start):
    # Only reap this worker. On macOS wait4 returns this process's peak RSS
    # in bytes, distinct from the compiler, relay and game test process.
    if host.poll() is not None:
        raise RuntimeError(f"Host exited early with {host.returncode}. See {output}")
    host.send_signal(signal.SIGTERM)
    limit = time.monotonic() + 25
    while time.monotonic() < limit:
        pid, status, stats = os.wait4(host.pid, os.WNOHANG)
        if pid:
            host.returncode = os.waitstatus_to_exitcode(status)
            usage = {"elapsed_seconds": round(time.monotonic() - start, 2),
                     "peak_rss_bytes_macos": stats.ru_maxrss,
                     "user_seconds": round(stats.ru_utime, 3),
                     "system_seconds": round(stats.ru_stime, 3)}
            (output / "usage.json").write_text(json.dumps(usage, indent=2) + "\n")
            return
        time.sleep(0.05)
    host.kill()
    host.wait()
    raise RuntimeError(f"Clean shutdown timed out. See {output}")


def run_host(args, output, save, play, *, create=False):
    output.mkdir()
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
        sock.bind(("127.0.0.1", 0))
        port = str(sock.getsockname()[1])
    cmd = [args.server, "--bind", "127.0.0.1", "--port", port, "--data", save]
    sampling = create and getattr(args, "pace_seconds", 0) > 0
    if sampling or (getattr(args, "abrupt", False) and not create):
        cmd.append("--status-json")
    if create:
        cmd.extend(["--new-players", str(args.players)])
    log = output / "server.log"
    start = time.monotonic()
    with log.open("w") as stream:
        host = subprocess.Popen(cmd, env={"HOME": str(output), "PATH": "/usr/bin:/bin"},
                                cwd=output, stdin=subprocess.DEVNULL, stdout=stream, stderr=subprocess.STDOUT)
    try:
        wait_for(host, log, f"UDP 127.0.0.1:{port}", 30)
        link = impaired_link(port, output / "network.json", max_peers=args.players + 3)
        with (measure(host, output, start) if sampling else nullcontext(),
              (link if args.impaired else nullcontext(port)) as client_port):
            play(client_port)
            # Let even a dropped disconnect time out naturally before stopping.
            limit = time.monotonic() + 35
            while not all_closed(log.read_text()):
                check(host.poll() is None and time.monotonic() < limit, f"Open lobbies. See {log}")
                time.sleep(0.1)
    finally:
        shutdown(host, output, start)
    if sampling:
        write_summary(output, args.players)
    world = read_snapshot(save)
    check(host.returncode == 0 and f"Shutdown saved revision {world['Revision']} (" in log.read_text(),
          f"Missing clean shutdown. See {log}")
    return world


def exercise(args, work, output, save, previous=None):
    def play(client_port):
        clock = previous["Calendar"]["TimeOfDay"] if previous else 600
        if previous and args.abrupt:
            clock = lose_clients(args, work, output, client_port, previous)
        protocol(SimpleNamespace(address="127.0.0.1", players=args.players, port=client_port,
                                 days=args.days, resume=previous is not None,
                                 resume_time=clock, pace_seconds=args.pace_seconds if not previous else 0),
                 work, output)

    world = run_host(args, output, save, play, create=previous is None)
    verify_farm(world, args.players, args.days, previous)
    return world


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--server", type=Path, required=True, help="Extracted release's start.sh")
    p.add_argument("--players", type=int, choices=(4, 8), default=8)
    p.add_argument("--days", type=int, default=1, help="1..112 nights")
    p.add_argument("--game", type=Path, default=DEFAULT_GAME)
    p.add_argument("--pace-seconds", type=int, default=0,
                   help="Pause 1..30 seconds each night and measure macOS host RSS every 5 seconds")
    mode = p.add_mutually_exclusive_group()
    mode.add_argument("--impaired", action="store_true")
    mode.add_argument("--abrupt", action="store_true",
                      help="Drop every socket after restart, wait for timeout and rejoin the same host")
    p.add_argument("--output", type=Path, help="New directory for logs and an isolated test farm")
    args = p.parse_args()
    if not 0 <= args.pace_seconds <= 30:
        p.error("Expected --pace-seconds in 0..30")
    args.server = args.server.expanduser().resolve()
    if not args.server.is_file() or not os.access(args.server, os.X_OK) or not 1 <= args.days <= 112:
        p.error("Expected an executable local server and 1..112 nights")
    if args.output:
        output = args.output.expanduser().resolve()
        output.mkdir(mode=0o700)
    else:
        output = Path(tempfile.mkdtemp(prefix="valley-soak-")).resolve()
    print(f"Evidence: {output}", flush=True)
    with tempfile.TemporaryDirectory(prefix="valley-client-") as directory:
        work = Path(directory).resolve()
        stage(args.game.expanduser().resolve(), work, None, False, lan_only=True)
        save = output / "farm"
        original = exercise(args, work, output / "play", save)
        (work / "home").rename(work / "play-home")
        restored = exercise(args, work, output / "resume", save, original)
        print(f"PASS {args.players} slots, {args.days} nights, day {restored['Calendar']['DayId']}, "
              f"revisions {original['Revision']} -> {restored['Revision']}, reverse rejoin")


if __name__ == "__main__":
    main()
