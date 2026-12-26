#!/usr/bin/env python3
"""Exercise an isolated standalone farm using the locally installed game libraries."""
import argparse
import ipaddress
import shutil
from pathlib import Path
import signal
import subprocess
import tempfile
import time

from run import DEFAULT_GAME, check, client_environment, network_client, stage, stop, wait_for

PRIVATE = tuple(ipaddress.IPv4Network(net) for net in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"))


def protocol(args, work, output):
    env = dict(client_environment(work), TEST_SERVER=str(args.address), CAPACITY=str(args.players),
               ENTRY_CLOCK=str(args.resume_time or 600))
    case = "capacity-resume" if args.resume else "capacity"
    result = network_client(work, output / "protocol.log", env, args.port, [case, str(args.days)],
                            90 + args.days * 30)
    check(f"CHECK {args.players}/{args.players} active, extra connection denied" in result, "missing full-farm denial")
    if args.players == 9:
        verb = "rejoined in reverse order" if args.resume else "joined"
        check(f"PASS LAN nine {verb} with 72 peer movements on day 1" in result, "missing ninth-player sync")
        if not args.resume:
            check("CHECK two claims for slot 9, one winner" in result and
                  "CHECK slot 9 released, reclaimed and visible to all players" in result,
                  "missing ninth-player contention or rejoin")
        return
    label = "four" if args.players == 4 else "eight"
    if args.resume:
        check(f"PASS LAN {label} players rejoined in reverse order on day {args.days+1}" in result,
              "missing restored roster")
    else:
        check(f"CHECK two claims for slot {args.players}, one winner" in result and
              f"CHECK slot {args.players} released, reclaimed" in result and
              f"PASS LAN {label} occupied beds" in result and result.count("MORNING ") == args.days,
              "incomplete roster or night test")


def isolate(runtime, home):
    # Some game runtimes fall back to the working directory for preferences
    # and logs, even when HOME differs. Give each window its own copy of the
    # driver, its own working directory and links to the local game libraries.
    (home / ".config").mkdir(parents=True)
    for source in runtime.iterdir():
        destination = home / source.name
        if source.is_symlink():
            destination.symlink_to(source.resolve())
        elif source.is_file():
            shutil.copy2(source, destination)
        elif source.name in ("smapi-internal", "Mods"):
            shutil.copytree(source, destination)


def launch_groups(players):
    # Wait for each pair to enter the world before opening the next menu.
    for role in range(1, players + 1, 2):
        yield (role, role + 1) if role < players else (role,)


def visit_address(address, port):
    # Match what players type in Join LAN Game on the default port.
    return str(address) if port == 24642 else f"{address}:{port}"


def check_ninth_join(text, log):
    events = iter(text.splitlines())
    for marker in ("CHECK LAN address prompt", "CHECK LAN address opened character selection",
                   "CHECK only slot nine offered", "JOINED 9 Farm day=1", "CHECK roster 9 on Farm"):
        check(marker in events, f"Missing or out of order {marker} in {log}")


def windowed(args, work, output, build, installer):
    # The game normally loads platform libraries through its desktop launcher.
    # These LAN-only tests use the game's own managed code with isolated homes.
    for name in ("libsteam_api.dylib", "libGalaxy64.dylib", "libGalaxyCSharpGlue.dylib"):
        link = work / name
        if link.is_symlink():
            link.unlink()
    if installer:
        from capacity_smapi import prepare
        modded = prepare(work, args.game.expanduser().resolve(), build, installer)
    sync = work / "sync"
    sync.mkdir()
    clients = {}
    mixed = {}
    case = "capacity-resume" if args.resume else "capacity"

    if args.visit_ninth:
        case = "ninth-visit"

    def launch(role, rejoin=False):
        address = visit_address(args.address, args.port) if role == 9 else f"{args.address}:{args.port}"
        name = f"client-{role}" + ("-rejoin" if rejoin else "")
        home = work / name
        env = dict(HOME=str(home), CFFIXED_USER_HOME=str(home), XDG_CONFIG_HOME=str(home / ".config"),
                   ROLE=str(role), CASE=case, CAPACITY=str(args.players), SYNC_DIR=str(sync),
                   REJOIN="1" if rejoin else "0", TEST_SERVER=address,
                   DYLD_LIBRARY_PATH=str(home), PATH="/usr/bin:/bin", LANG="en_US.UTF-8",
                   SDL_AUDIODRIVER="dummy", ALSOFT_DRIVERS="null")
        runtime, assembly = work, "client.dll"
        log = output / f"{name}.log"
        if installer and role % 2 == 0:
            runtime, assembly = modded, "StardewModdingAPI.dll"
            mixed[log] = (home, role)
            env["SMAPI_NO_TERMINAL"] = "1"
        isolate(runtime, home)
        with log.open("w") as stream:
            clients[log] = subprocess.Popen(["./runner", "./libhostfxr.dylib", "./" + assembly],
                                           env=env, cwd=home, stdin=subprocess.DEVNULL,
                                           stdout=stream, stderr=subprocess.STDOUT)
        return log

    def healthy():
        for log, proc in clients.items():
            text = log.read_text(errors="replace")
            check("NETWORK_ERROR" not in text and "FAILED " not in text and
                  (proc.poll() is None or "RETURNED_TO_TITLE" in text), f"{log}\n{text[-1200:]}")

    try:
        groups = [(9,)] if args.visit_ninth else launch_groups(args.players)
        for group in groups:
            logs = [launch(group[0])]
            if len(group) == 2:
                wait_for(clients[logs[0]], logs[0], "CHECK two simultaneous choices", 70)
                logs.append(launch(group[1]))
            else:
                wait_for(clients[logs[0]], logs[0], "CHECK only slot nine offered", 70)
            for slot, log in zip(group, logs):
                wait_for(clients[log], log, f"JOINED {slot} ", 75)
                healthy()
            print(f"Selected {group[-1]}/{args.players}", flush=True)

        departing = None
        if not args.resume:
            departing = output / f"client-{args.players}.log"
            deadline = time.monotonic() + 90
            expected_witnesses = 0 if args.visit_ninth else args.players - 1
            while clients[departing].poll() is None or len(list(sync.glob("left.*"))) != expected_witnesses:
                healthy()
                check(time.monotonic() < deadline, f"Departure not seen on every window. See {output}")
                time.sleep(.15)
            log = launch(args.players, rejoin=True)
            wait_for(clients[log], log, f"JOINED {args.players} ", 120)
            print(f"Rejoined slot {args.players}", flush=True)
        deadline = time.monotonic() + 180
        while any(proc.poll() is None for proc in clients.values()):
            healthy()
            check(time.monotonic() < deadline, f"Timed out. See {output}")
            time.sleep(.15)
        for log, proc in clients.items():
            text = log.read_text(errors="replace")
            # As in run.py, some macOS builds kill the process after exiting to title.
            check(proc.returncode in (0, -signal.SIGKILL) and "ASSEMBLY 1.6.15." in text and
                  not any(marker in text for marker in ("NETWORK_ERROR", "Exception", "FAILED ")) and
                  f"PASS {case}\nRETURNED_TO_TITLE" in text, f"{log}\n{text[-1200:]}")
            if log in mixed:
                home, role = mixed[log]
                check("SMAPI 4.5.2" in text and f"CHECK rendered local HUD for {role}\n" in text,
                      f"The SMAPI HUD did not run in {log}")
                smapi_logs = list(home.rglob("SMAPI-latest.txt"))
                check(len(smapi_logs) == 1, f"Expected an isolated SMAPI log for {log}")
                smapi = smapi_logs[0].read_text(errors="replace")
                check("SMAPI 4.5.2 with Stardew Valley 1.6.15" in smapi and "Roster Overlay 1.0.0" in smapi,
                      f"Wrong SMAPI or HUD version in {log}")
                errors = [line for line in smapi.splitlines() if " ERROR " in line and
                          not line.endswith("ERROR game] Error connecting to Steam.")]
                check(not errors, f"SMAPI errors in {log}: {errors[:3]}")
            if args.players == 9:
                rejoin = log.name == "client-9-rejoin.log"
                if log.name == "client-9.log" or rejoin:
                    check_ninth_join(text, log)
                if args.visit_ninth:
                    start, end = (66, 68) if rejoin else (68, 66)
                    check(f"CHECK visitor walked {start} to {end}" in text, f"Missing visit walk in {log}")
                    continue
                phases = ["restored", "east"] if args.resume else []
                if not args.resume:
                    if not rejoin:
                        phases.extend(["spawn", "west"])
                    if log != departing:
                        phases.extend(["reclaimed", "returned"])
                        check("CHECK roster 9 on Cabin" in text, f"Missing map transition in {log}")
                for phase in phases:
                    check(f"CHECK positions {phase} 9/9" in text, f"Missing {phase} in {log}")
            if log == departing:
                check("CHECK leave while others stay" in text, f"Missing departure in {log}")
            elif args.players != 9:
                check(text.count("CHECK farm slot ") == args.players and
                      (args.resume or text.count("CHECK wake position ") == args.players),
                      f"Missing position checks in {log}")
        if installer:
            check(len(mixed) == args.players // 2 + (not args.resume), "Missing modded client")
            print(f"PASS {args.players // 2} vanilla + {args.players // 2} SMAPI and local HUD", flush=True)
        if args.visit_ninth:
            check(len(clients) == 2, "Expected two ninth-player visits")
            print("PASS two graphical visits in slot nine alongside eight UDP observers", flush=True)
        else:
            print(f"PASS {args.players}/{args.players} graphical clients {case}", flush=True)
    finally:
        for proc in clients.values():
            stop(proc, signal.SIGTERM)
        for log, (home, _) in mixed.items():
            for latest in home.rglob("SMAPI-latest.txt"):
                shutil.copyfile(latest, log.with_suffix(".smapi.txt"))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--game", type=Path, default=DEFAULT_GAME)
    p.add_argument("--address", required=True, type=ipaddress.IPv4Address, help="Use a disposable test farm")
    p.add_argument("--port", type=int, default=24642)
    roster = p.add_mutually_exclusive_group(required=True)
    roster.add_argument("--players", type=int, choices=(4, 8))
    roster.add_argument("--ninth-join", dest="players", action="store_const", const=9,
                        help="Test the ninth vanilla join on an isolated probe host, without sleeping")
    roster.add_argument("--visit-ninth", action="store_true",
                        help="Open one game window twice against a fresh --hold-eight probe")
    p.add_argument("--days", type=int, help="Nights to play, or nights already played with --resume (default 1)")
    p.add_argument("--windowed", action="store_true", help="Open one graphical game window per slot")
    p.add_argument("--smapi-installer", type=Path,
                   help="Use the local SMAPI 4.5.2 installer zip for even-numbered windows")
    p.add_argument("--resume", action="store_true", help="Check the same farm after a clean server restart")
    p.add_argument("--resume-time", type=int, metavar="HHMM",
                   help="Saved Calendar.TimeOfDay for a headless --resume (default 600)")
    p.add_argument("--output", type=Path, help="New directory for logs")
    args = p.parse_args()
    if not args.address.is_loopback and not any(args.address in net for net in PRIVATE):
        p.error("Select a loopback or private IPv4 test host")
    if not 1 <= args.port <= 65535 or args.days is not None and not 1 <= args.days <= 112:
        p.error("Expected port 1..65535 and days 1..112")
    if args.visit_ninth:
        if args.resume:
            p.error("--visit-ninth expects a fresh --hold-eight probe")
        args.players, args.windowed = 9, True
    if args.players == 9:
        if args.days is not None or args.smapi_installer:
            p.error("Ninth-player probes use vanilla clients and do not support --days")
        args.days = 0
    elif args.days is None:
        args.days = 1
    if args.windowed and args.days > 1:
        p.error("The windowed test covers exactly one night")
    if args.resume_time is not None:
        clock = args.resume_time
        if not args.resume or args.windowed or not 600 <= clock < 2600 or clock % 100 >= 60 or clock % 10:
            p.error("Use --resume-time with a headless --resume and a valid 10-minute game time")
    installer = None
    if args.smapi_installer:
        if not args.windowed:
            p.error("--smapi-installer requires --windowed")
        from capacity_smapi import verified
        installer = verified(args.smapi_installer.expanduser())
        if not installer:
            p.error("Expected the verified SMAPI 4.5.2 installer zip")
    if args.output:
        output = args.output.expanduser().resolve()
        output.mkdir(mode=0o700)
    else:
        output = Path(tempfile.mkdtemp(prefix="valley-capacity-"))
    print(f"Test logs: {output}", flush=True)
    with tempfile.TemporaryDirectory(prefix="valley-client-") as directory:
        work = Path(directory).resolve()
        build = stage(args.game.expanduser().resolve(), work, None, args.windowed, lan_only=True)
        if args.windowed:
            windowed(args, work, output, build, installer)
        else:
            protocol(args, work, output)


if __name__ == "__main__":
    main()
