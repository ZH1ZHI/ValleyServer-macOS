"""Recheck the two-player pickup race from a stopped --forage-journey race directory."""
import argparse
from collections import Counter
import json
from pathlib import Path
import re
import uuid

from audit_journey import audit_stops
from farm_snapshot import check, digest, read_snapshot
from forage_journey import RACE, validate

STAGES = ("spring", "spring-resume", "spring-market", "race-start", "race-confirm", "race-refresh", "race-return")


def traffic(peers):
    keys = {"received", "dropped", "forwarded", "duplicates", "delayed"}
    check(len(peers) == 2 and all(set(peer) == {"up", "down"} for peer in peers), "Missing client traffic")
    total = Counter()
    for peer in peers:
        for link in peer.values():
            check(set(link) == keys and all(type(v) is int and v >= 0 for v in link.values()) and
                  link["received"] == link["forwarded"] + link["dropped"] and link["forwarded"] > 0 and
                  max(link["duplicates"], link["delayed"]) <= link["forwarded"], "Inconsistent datagram counts")
            total.update(link)
    check(all(total.values()), "Incomplete network impairment")
    return total


def race_receipts(case, client, owners):
    """The refresh stage checks the old winner before sleeping and both owners after the next pickup."""
    expected = []
    for count in ([1, 2] if case == "race-refresh" else [len(owners)]):
        for player in (1, 2):
            quantity = int(player in owners[:count])
            expected.append(f"player {player} silver {quantity} XP {14 + 7 * quantity}")
    check(re.findall(r"^RACE (.*)$", client, re.M) == expected, "Client inventory or XP differs from saved pickups")


def report(folder, *, impaired=False):
    rows = [json.loads(line) for line in (folder / "journey.jsonl").read_text().splitlines()]
    check(tuple(row["case"] for row in rows) == STAGES, "Incomplete or reordered pickup race")
    stages = []
    total = Counter()

    def observe(path, case, world, client):
        validate(case, world, 1)
        stage = dict(case=case, day=world["Calendar"]["DayId"], revision=world["Revision"],
                     gold=world["Wallet"]["Gold"].get("0", 0), flows=len(world["ItemFlows"]))
        if case in RACE:
            owners = [int(f["Change"]["InventoryId"].split(":")[1]) for f in world["ItemFlows"][8:]]
            race_receipts(case, client, owners)
            stage["pickup_order"] = owners
            stage["foraging_xp"] = {p["Id"]: p["Skills"]["Foraging"]["Experience"] for p in world["Players"]}
        network = path / "network.json"
        check(network.exists() == impaired, "Run with --impaired only for a complete impaired journey")
        if impaired:
            stage["traffic"] = traffic(json.loads(network.read_bytes()))
            total.update(stage["traffic"])
        stages.append(stage)

    world, proof = audit_stops(folder, rows, on_stop=observe)
    check(world == read_snapshot(folder / "spring/world") and str(uuid.UUID(world["WorldId"])) == world["WorldId"]
          and re.fullmatch(r"\d+\.\d+\.\d+\.\d+", rows[0]["client"]), "Wrong final save or client version")
    check(proof["shipments"] == 4 and proof["native_bin_clicks"] in (0, 4), "Expected four shipped stacks")
    return dict(format=1, mode="headless-loopback", world=world["WorldId"], client=rows[0]["client"],
                builds=proof["builds"], object_id=20, quality="Silver", location="Mountain", tile=[14, 37],
                native_bin_clicks=proof["native_bin_clicks"], stages=stages, traffic=total if impaired else None,
                final_digest=digest(world))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("evidence", type=Path)
    parser.add_argument("--impaired", action="store_true", help="Require both peers' network counters at every stop")
    args = parser.parse_args()
    print(json.dumps(report(args.evidence, impaired=args.impaired), indent=2))
