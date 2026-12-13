"""Collect one stopped farm's evidence. Never starts a lobby or determines a graphical pass."""
import argparse
import json
from pathlib import Path
import re
import subprocess

from farm_snapshot import check, digest, read_snapshot

# A server console may also contain IPs, names, paths, session IDs and chat.
# Copy no free text from it. Restrict map names even in otherwise valid lines.
MAPS = set(("Cabin Farm BusStop Town CommunityCenter Forest WizardHouse SeedShop AnimalShop "
            "Backwoods Mountain Beach FishShop Woods Mine UndergroundMine1 UndergroundMine2 "
            "Desert BoatTunnel IslandSouth").split())
ACTIONS = {"open", "inspect", "learn", "gather", "plant", "harvest", "fish", "buy", "ship",
           "offer", "pay", "sleep", "repair", "travel", "rejoin"}
RIDE = re.compile(r"Player ([1-4]): (\w+) -> (\w+) \((\d{1,3}(?:\.\d+)?), (\d{1,3}(?:\.\d+)?)\)")


def summarize(log, manifest, world, report, build, client, previous=None, blocked=None, tile=None):
    check(re.fullmatch("[0-9a-f]{7,40}", build) and re.fullmatch(r"\d{1,5}(?:\.\d{1,5}){2,3}", client),
          "Expected a commit hash and a numeric game version")
    revision = world["Revision"]
    stops = re.findall(r"^Shutdown saved revision (\d+) \(([a-f0-9]{32})\)$", log, re.M)
    check(len(stops) == 1 and int(stops[0][0]) == revision and
          manifest["Current"]["File"] == f"snapshot-{stops[0][1]}.json",
          "Use exactly one clean shutdown log for the current saved generation")
    check(report["Format"] == 1 and report["SceneTest"] is False and "travel.practice" not in world["TeamFlags"] and
          all(report[k] == world[k] for k in ("WorldId", "Revision", "Calendar")),
          "Wrong farm, scene test or stale report")
    # The projected FarmReport comes only from the local --farm-report command.
    # Include the remaining, private state only as a comparison digest.
    result = dict(source="server-session", declared_build=build, declared_client=client,
                  state_sha256=digest({k: v for k, v in world.items() if k != "Revision"}),
                  farm=report, joins=[], moves=[], mornings=[])
    for line in log.splitlines():
        if m := re.fullmatch(r"Introduced player ([1-4]) with \d+ scenes from revision (\d+)", line):
            result["joins"].append(dict(player=int(m[1]), revision=int(m[2])))
        elif m := RIDE.fullmatch(line):
            if m[2] in MAPS and m[3] in MAPS:
                result["moves"].append(dict(player=int(m[1]), origin=m[2], destination=m[3],
                                            x=float(m[4]), y=float(m[5])))
        elif m := re.fullmatch(r"Day (\d+) resumed for ([1-4]) players?", line):
            result["mornings"].append(dict(day=int(m[1]), players=int(m[2])))
    if previous is not None:
        prior = previous["farm"]
        check(previous["source"] == result["source"] and prior["WorldId"] == world["WorldId"] and
              prior["Revision"] < revision and prior["Calendar"]["DayId"] <= world["Calendar"]["DayId"],
              "Previous record is for a different farm or an equal/later generation")
        result["comparison"] = dict(previous_revision=prior["Revision"],
                                    joined_at_previous_revision=bool(result["joins"]) and
                                    result["joins"][0]["revision"] == prior["Revision"],
                                    unchanged_except_revision=result["state_sha256"] == previous["state_sha256"])
    check(tile is None or (blocked and len(tile) == 2 and all(0 <= n <= 999 for n in tile)),
          "Use --tile X Y with --blocked and coordinates from 0 to 999")
    if blocked:
        day, location, action, item = blocked
        check(day.isascii() and day.isdigit() and 1 <= int(day) <= world["Calendar"]["DayId"] and
              location in MAPS and action in ACTIONS and (item == "-" or re.fullmatch("[0-9]{1,6}", item)),
              "Use a reached day number, route map, supported action and numeric item ID or -")
        result["blocked"] = dict(day=int(day), location=location, action=action, item=None if item == "-" else int(item))
        if tile is not None:
            result["blocked"]["tile"] = list(tile)
    return result


def collect(server, data, log, build, client, previous=None, blocked=None, tile=None):
    before = (data / "current.json").read_bytes()
    world = read_snapshot(data)
    raw = subprocess.check_output([server.resolve(), "--data", data.resolve(), "--farm-report"],
                                  stdin=subprocess.DEVNULL, stderr=subprocess.PIPE, timeout=60)
    check((data / "current.json").read_bytes() == before, "Farm changed during capture")
    prior = json.loads(previous.read_bytes()) if previous else None
    return summarize(log.read_text(errors="replace"), json.loads(before), world, json.loads(raw),
                     build, client, prior, blocked, tile)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", type=Path, required=True, help="Local release launcher with --farm-report")
    parser.add_argument("--data", type=Path, required=True, help="Stopped ordinary farm")
    parser.add_argument("--log", type=Path, required=True, help="One session's server output")
    parser.add_argument("--build", required=True, help="Hosting commit hash")
    parser.add_argument("--client", required=True, help="Game version, e.g. 1.6.15.24356")
    parser.add_argument("--previous", type=Path, help="Optional earlier record from the same world")
    parser.add_argument("--blocked", nargs=4, metavar=("DAY_ID", "MAP", "ACTION", "OBJECT_ID"),
                        help="First observed blocker. Actions include " + ", ".join(sorted(ACTIONS)))
    parser.add_argument("--tile", nargs=2, type=int, metavar=("X", "Y"), help="Optional tile for --blocked")
    try:
        print(json.dumps(collect(**vars(parser.parse_args())), indent=2))
    except (OSError, ValueError, KeyError, RuntimeError, subprocess.SubprocessError) as error:
        parser.error(str(error) if isinstance(error, RuntimeError) else "Cannot read the log, report or committed farm")
