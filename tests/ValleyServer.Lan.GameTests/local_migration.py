#!/usr/bin/env python3
"""Restore a stopped test farm into a new directory and fill its roster on loopback."""
import argparse
from collections import Counter
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile

from farm_snapshot import check, read_snapshot
from local_capacity import run_host, verify_farm
from run import DEFAULT_GAME, client_environment, network_client, stage


def independent_output(path):
    path = path.expanduser().resolve()
    for parent in (path, *path.parents):
        check(not (parent / "current.json").exists(), "Keep evidence outside all farm directories")
    path.mkdir(mode=0o700)
    return path


def copy_pair(source, target):
    # Only these bytes enter the rehearsal. The host never acquires the source
    # directory lock, follows its links, rotates its files or scans old generations.
    def read_file(name):
        file = source / name
        check(not file.is_symlink() and file.is_file(), "Expected an ordinary manifest and two local snapshots")
        return file.read_bytes()

    target.mkdir(mode=0o700)
    raw = read_file("current.json")
    manifest = json.loads(raw)
    pair = {}
    for label in ("Current", "Previous"):
        ref = manifest.get(label)
        if label == "Previous" and ref is None:
            continue
        name = ref["File"]
        check(re.fullmatch(r"snapshot-[a-f0-9]{32}\.json", name), "Invalid snapshot filename")
        (target / name).write_bytes(read_file(name))
        pair[label] = ref
    (target / "current.json").write_text(json.dumps(pair))
    world = read_snapshot(target)
    check(raw == read_file("current.json"), "Stop the farm before copying it")
    return world


def check_expansion(before, after, count):
    check(after["Revision"] == before["Revision"] + 1 and len(before["Players"]) * 2 == count and
          [p["Id"] for p in after["Players"]] == list(range(1, count + 1)), "Unexpected capacity step")
    for old, new in zip(before["Players"], after["Players"]):
        check(dict(old, BedPosition=new["BedPosition"]) == new, "Changed an existing character")
    bags = {b["Id"]: b for b in after["Entities"]["Inventories"]}
    for bag in before["Entities"]["Inventories"]:
        check(bags.pop(bag["Id"], None) == bag, "Existing inventory changed")
    check(set(bags) == {f"player:{i}" for i in range(len(before["Players"]) + 1, count + 1)},
          "Unexpected new inventory")
    expected = dict(before, Players=after["Players"], Revision=after["Revision"],
                    Entities=dict(before["Entities"], Inventories=after["Entities"]["Inventories"]))
    check(expected == after, "Expansion changed other world state")


def roster_plan(world):
    bags = {b["Id"]: b["Slots"] for b in world["Entities"]["Inventories"]}
    roles = []
    for p in sorted(world["Players"], key=lambda role: role["Id"]):
        role = p["Id"]
        pos = p["ResumePosition"]
        # The farm packet includes the cabin. The shop and dock arrive separately.
        check(p["ResumeLocationId"] in ("Farm", "Cabin", "ScienceHouse", "BoatTunnel"),
              "Expected players on the farm, in the cabin, at Robin's counter or at the island dock")
        check(role == len(roles) + 1, "Nonstandard roster")
        water = [[i, obj["Instance"]["UpgradeLevel"], obj["Instance"]["Charge"]]
                 for i, obj in enumerate(bags[f"player:{role}"]) if obj and obj["DefinitionId"] == "watering-can"]
        roles.append(dict(map=p["ResumeLocationId"], x=pos["X"], y=pos["Y"], water=water))
    # Count animals by their assigned home even while they are grazing outside.
    entities = world["Entities"]
    residents = Counter(a["HomeId"] for a in entities.get("Animals", []))
    homes, wells = [], []
    for building in entities.get("Buildings", []):
        origin = building["Origin"]
        x, y = int(origin["X"]), int(origin["Y"])
        if building["Kind"] in (4, 5) and building["Level"] > 0:  # coop, livestock barn
            homes.append([x, y, residents[building["Id"]]])
        elif building["Kind"] == 6:  # well
            wells.append([x, y, building["Project"]["DaysLeft"] if building["Project"] else 0])
    return dict(day=world["Calendar"]["DayId"], clock=world["Calendar"]["TimeOfDay"],
                roles=roles, homes=homes, wells=wells)


def verify_join(before, after):
    verify_farm(after, len(before["Players"]), before["Calendar"]["DayId"] - 1, before)
    for key in ("Players", "Restoration", "TeamFlags"):
        check(after[key] == before[key], f"Unexpected {key} change after full rejoin")


def restore(args, output):
    src, save = output / "source-pair", output / "restored"
    world = copy_pair(args.source, src)
    count = len(world["Players"])
    check(count in (2, 4, 8) and count <= args.players, "Expected a 2, 4 or 8 slot farm and no shrinking")
    roster_plan(world)

    def invoke(directory, *options):
        command = [args.server, "--data", directory, "--expect-world", world["WorldId"], *options]
        result = subprocess.run(command, cwd=output, timeout=60, check=True, stdout=subprocess.PIPE,
                                env={"PATH": "/usr/bin:/bin", "HOME": str(output)})
        return json.loads(result.stdout)

    invoke(src, "--restore-to", save)
    check(read_snapshot(src, pair=True) == read_snapshot(save, pair=True), "Restored generations differ")
    while count < args.players:
        count *= 2
        receipt = invoke(save, "--expand-players", str(count))
        backup = Path(receipt["Backup"]).resolve()
        check(backup.parent == output and read_snapshot(backup) == world, "Missing or different step backup")
        updated = read_snapshot(save)
        check_expansion(world, updated, count)
        world = updated
        print(f"PASS verified backup and expansion to {count} slots", flush=True)
    return save, world


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", type=Path, required=True, help="Extracted release's start.sh")
    parser.add_argument("--source", type=Path, required=True, help="Stopped test farm with current.json")
    parser.add_argument("--players", type=int, choices=(4, 8), default=8)
    parser.add_argument("--game", type=Path, default=DEFAULT_GAME)
    parser.add_argument("--output", type=Path, help="New private folder for copied saves and logs")
    parser.add_argument("--impaired", action="store_true")
    args = parser.parse_args()
    args.server = args.server.expanduser().resolve(strict=True)
    args.source = args.source.expanduser().resolve(strict=True)
    if not args.server.is_file() or not os.access(args.server, os.X_OK):
        parser.error("Expected an executable local server")
    output = independent_output(args.output) if args.output else Path(tempfile.mkdtemp(prefix="valley-restore-")).resolve()
    print(f"Evidence: {output}", flush=True)
    save, before = restore(args, output)
    run = output / "rejoin"
    with tempfile.TemporaryDirectory() as tmp:
        work = Path(tmp).resolve()
        stage(args.game.expanduser().resolve(), work, None, False, lan_only=True)
        env = dict(client_environment(work), RESTORED_ROSTER=json.dumps(roster_plan(before)))

        def play(port):
            log = network_client(work, run / "protocol.log", env, port, ["restored-roster"], 120)
            check("extra connection denied" in log and "PASS LAN" in log and "rejoined in reverse order" in log,
                  "Incomplete restored roster check")

        after = run_host(args, run, save, play)
        verify_join(before, after)
        print(f"PASS restored {args.players} players, day {after['Calendar']['DayId']}, "
              f"revisions {before['Revision']} -> {after['Revision']}, state preserved")


if __name__ == "__main__":
    main()
