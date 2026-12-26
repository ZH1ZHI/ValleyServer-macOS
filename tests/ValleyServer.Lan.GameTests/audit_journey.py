"""Recheck the stopped ordinary island journey offline and emit only structured evidence."""
import argparse
from collections import Counter
import csv
import json
from pathlib import Path
import re
import sys
import uuid

import center_journey as center
from farm_snapshot import archived_stop, check, read_snapshot
from forage_journey import check_bin_clicks, check_history, verify_nights


MILESTONES = (
    "spring", "spring-resume", "spring-intro", "spring-scroll", "spring-wizard", "spring-donate", "spring-confirm",
    "winter-confirm", "vault-first", "vault-confirm", "vault-last", "bus-repair", "bus-trip", "bus-confirm",
    "crops-confirm", "desert-harvest", "crafts-confirm", "mine-offer", "capital-confirm", "hay-shop",
    "center-confirm", "parts-confirm", "dock-repair", "ferry-open", "embark", "ferry-confirm",
)
SHOPS = ("SeedShop", "AnimalShop", "Forest")
COUNTERS = {"SeedShop": "4,18", "AnimalShop": "12,15", "FishShop": "4,5"}
ITEM_IDS = {"turnip": 24, "bean": 188, "wood": 388, "stone": 390, "quality-fertilizer": 369, "retaining-soil": 370}
RIDES = {
    "bus-trip": ("BusStop", "Desert", "18, 28.25", "22, 10.25", 500),
    "embark": ("BoatTunnel", "IslandSouth", "21, 43.25", "6, 9.25", 1000),
}
RIDES["desert-harvest"] = RIDES["bus-trip"]
NOTES = ("14,5", "14,23", "40,10", "63,14", "55,6", "46,12")
PROMPTS = {
    "bus-trip": ("1 BusStop 17,11 Bus", "2 BusStop 17,11 Bus",
                 "1 Desert 18,27 DesertBus", "2 Desert 18,27 DesertBus"),
    "dock-repair": ("1 BoatTunnel 4,9 WillyBoatDonateBatteries", "1 BoatTunnel 6,8 WillyBoatDonateHardwood",
                    "1 BoatTunnel 8,10 WillyBoatDonateIridium"),
    "embark": ("1 BoatTunnel 4,9 Boat", "2 BoatTunnel 4,9 Boat",
               "1 IslandSouth 19,43 LeaveIsland", "2 IslandSouth 19,43 LeaveIsland"),
}
PROMPTS["desert-harvest"] = PROMPTS["bus-trip"]
REPAIR_MAIL = {"WillyBoatDonateBatteries": "willyBoatTicketMachine",
               "WillyBoatDonateHardwood": "willyBoatHull", "WillyBoatDonateIridium": "willyBoatAnchor"}


def object_id(flow):
    key = flow["Item"]["DefinitionId"]
    return ITEM_IDS[key] if key in ITEM_IDS else int(key.removeprefix("cc-").removeprefix("seed-"))


def retail_id(flow):
    if flow["Item"]["DefinitionId"] == "fishing-rod":
        return "(T)BambooPole"
    return f"(O){object_id(flow)}"


def checkpoint(saved, server, revision, prior, *, first=False, archive=None, sha=None):
    starts = re.findall(r"^Introduced player (\d+) with \d+ scenes from revision (\d+)$", server, re.M)
    actors = ("1", "2") if first else ("2", "1")
    check(starts == [(actors[0], str(prior)), (actors[1], str(prior + 1))], "Login order or saved revision changed")
    stops = re.findall(r"^Shutdown saved revision (\d+) \(([a-f0-9]{32})\)$", server, re.M)
    check(len(stops) == 1 and int(stops[0][0]) == revision, "Not a single clean stop at the reported revision")
    name = f"snapshot-{stops[0][1]}.json"
    # Earlier evidence directories kept all generations in the live farm.
    world = json.loads((saved / name).read_bytes()) if sha is None else archived_stop(archive, name, sha)
    check(world["Revision"] == revision and "travel.practice" not in world["TeamFlags"],
          "Wrong generation or scene test")
    return world


def counter_orders(client, flows):
    """Older packet-only runs carry no evidence of opening the installed menu."""
    lines = re.findall(r"^COUNTER (.*)$", client, re.M)
    if not lines:
        return 0
    expected = []
    for f in flows:
        t = f.get("Retail")
        if not t or t["Shop"] == "Forest":
            continue
        shop = t["Shop"]
        expected.append(f"{shop} {COUNTERS[shop]} day {t['Day']} item {retail_id(f)} "
                        f"unit {t['UnitPrice']} buyer {t['PlayerId']}")
    check(lines == expected, "Counter, merchandise or buyer differs from the installed menu")
    return len(lines)


def checkouts(client, flows):
    """Match completed native cursor-to-inventory clicks to retail receipts."""
    lines = re.findall(r"^CHECKOUT (.*)$", client, re.M)
    if not lines:
        return 0
    expected = []
    for f in flows:
        if trade := f.get("Retail"):
            shop = "Traveler" if trade["Shop"] == "Forest" else trade["Shop"]
            expected.append(f"{trade['PlayerId']} {shop} {retail_id(f)} x{trade['Quantity']} slot {f['Change']['Slot']}")
    check(lines == expected, "Checkout does not match the buyer, shop, item, quantity or backpack slot")
    return len(lines)


def delivery_dates(client, first_day, flows):
    """A market visit may cover many days. Use client mornings, not the final save date."""
    day = first_day
    contacts = []
    for line in client.splitlines():
        if m := re.fullmatch(r"MORNING (\d+)", line):
            day = int(m[1])
        elif m := re.fullmatch(r"CHECK player [12] donated \(O\)(\d+) x(\d+) grade \d+ to \d+/\d+", line):
            contacts.append(("offering", int(m[1]), int(m[2]), day))
        elif m := re.fullmatch(r"DOCK (\w+) \(O\)(\d+) x(\d+) closed until tomorrow", line):
            key, number, count = m[1], int(m[2]), int(m[3])
            check(key == {787: "willyBoatTicketMachine", 709: "willyBoatHull", 337: "willyBoatAnchor"}.get(number),
                  "Wrong dock part")
            contacts.append(("boat", number, count, day))
    deliveries = [f for f in flows if f["RuleReference"].startswith(("offering:", "boat:"))]
    expected = [(f["RuleReference"].split(":")[0], object_id(f), f["Item"]["Quantity"]) for f in deliveries]
    check([r[:3] for r in contacts] == expected, "Missing or duplicated delivery record")
    return {f["WorldRevision"]: r[3] for f, r in zip(deliveries, contacts)}


def material_rows(flows, days):
    """Attribute each verified withdrawal to the sources still in that player's slot."""
    stacks = {}
    for flow in flows:
        change, item = flow["Change"], flow["Item"]
        key = change["InventoryId"], change["Slot"]
        qty = item["Quantity"]
        action, *details = flow["RuleReference"].split(":")
        before = change["Before"]["Quantity"] if change["Before"] else 0
        if key not in stacks:
            # verify_ledger already constrains opening stacks to the starter kit.
            stacks[key] = Counter({"starter": before}) if before else Counter()
        stack = stacks[key]
        check(sum(stack.values()) == before, "Lost material source")
        if flow["Kind"] == 0:
            place = flow["Retail"]["Shop"] if action == "shop" else details[0]
            check(action in ("shop", "harvest", "forage") and re.fullmatch("[A-Za-z0-9]+", place),
                  "Invalid material origin")
            stack[f"{action} {place}"] += qty
            continue
        # Several locations may have supplied one wood or stone stack.
        # A partial withdrawal has a definite source only for a single origin.
        check(before >= qty and (before == qty or len(stack) == 1), "Ambiguous partial withdrawal")
        if action in ("offering", "boat"):
            bundle, slot = map(int, details) if action == "offering" else ("boat", "")
            grade = {0: "Normal", 1: "Silver", 2: "Gold", 3: "Iridium"}[item["Quality"]]
            origins = " + ".join(f"{name} x{min(count, qty)}" for name, count in sorted(stack.items()))
            yield dict(day=days[flow["WorldRevision"]], revision=flow["WorldRevision"],
                       player=int(key[0].split(":")[1]), bundle=bundle, slot=slot, object_id=object_id(flow),
                       quantity=qty, quality=grade, sources=origins)
        if before == qty:
            stack.clear()
        else:
            stack[next(iter(stack))] -= qty


def check_answers(case, client, required=False):
    """An available dialogue alone does not show that its Yes action succeeded."""
    lines = re.findall(r"^(?:PROMPT|ANSWER) .*$", client, re.M)
    if not required and not any(line.startswith("ANSWER ") for line in lines):
        return 0
    expected = []
    for prompt in PROMPTS.get(case, ()):
        player, _, _, key = prompt.split()
        fare = {"Boat": 1000, "Bus": 500}.get(key, 0)
        expected.extend((f"PROMPT {prompt}", f"ANSWER {player} {key} fare {fare} repair {REPAIR_MAIL.get(key, '-')}"))
    check(lines == expected, f"Missing or unexpected travel answer at {case}")
    return len(expected) // 2


def check_menus(case, day, client, flows):
    """Require the installed menus for every action in the current driver."""
    events = re.findall(r"^EVENT (.*)$", client, re.M)
    check(events == ([f"112 player {p} day {day} eligible once" for p in (1, 2)] if case == "spring-wizard" else []),
          f"Missing or repeated wizard visit at {case}")
    prompts = re.findall(r"^PROMPT (.*)$", client, re.M)
    check(tuple(prompts) == PROMPTS.get(case, ()), f"Wrong travel prompt or rider at {case}")
    counters = [f for f in flows if f.get("Retail") and f["Retail"]["Shop"] != "Forest"]
    check(counter_orders(client, flows) == len(counters), f"Missing counter at {case}")
    carts = [(t["Day"], t["PlayerId"], object_id(f), t["Quantity"])
             for f in flows if (t := f.get("Retail")) and t["Shop"] == "Forest"]
    actual = re.findall(r"^CART day (\d+) buyer (\d+) \(O\)(\d+) x(\d+) left \d+$", client, re.M)
    check([tuple(map(int, r)) for r in actual] == carts, f"Wrong cart day, buyer or stock at {case}")

    expected = [(1, 1), (2, 1)] if case == "spring-scroll" else []
    previous = None
    for f in flows:
        if not f["RuleReference"].startswith("offering:"):
            previous = None
            continue
        payer = int(f["Change"]["InventoryId"].split(":")[1])
        bundle = int(f["RuleReference"].split(":")[1])
        if previous != (payer, bundle):
            room = next(i for i, ids in enumerate(center.ROOMS) if bundle in ids)
            expected.append((payer, room))
            previous = payer, bundle
    if case == "winter":
        expected.append((2, 4))
    if case in ("vault-first", "vault-last"):
        expected = [(1 if case == "vault-first" else 2, 4)] * 2
    markers = re.findall(r"^(?:NOTE|MENU) .*$", client, re.M)
    wanted = [line for p, room in expected for line in (f"NOTE {p} {room} {NOTES[room]}", f"MENU {p} room {room}")]
    check(markers == wanted, f"Wrong note menu, reader or room at {case}")


def account(case, client, server, before, after, flows):
    """Match each step to both client receipts and authoritative inventory and wallet changes."""
    revenue = sum(center.PRICES[object_id(f)] * f["Item"]["Quantity"]
                  for f in flows if f["RuleReference"].startswith("shipping:"))
    sales = re.findall(r"^SHIPPED \d+ (\d+) \d+$", client, re.M)
    check(sum(map(int, sales)) == revenue, f"Shipment mismatch in {case}")
    purchases = [(t["PlayerId"], retail_id(f), t["Quantity"], t["UnitPrice"] * t["Quantity"])
                 for f in flows if (t := f.get("Retail"))]
    receipts = re.findall(r"^PURCHASE (\d+) item (\S+) x(\d+) paid (\d+) balance \d+$", client, re.M)
    actual = [(int(p), "(O)" + item if item.isdigit() else item, int(n), int(cost)) for p, item, n, cost in receipts]
    check(actual == purchases, f"Purchase mismatch in {case}")
    donations = []
    for f in flows:
        if not f["RuleReference"].startswith("offering:"):
            continue
        _, bundle, slot = f["RuleReference"].split(":")
        item = f["Item"]
        donations.append((int(f["Change"]["InventoryId"].split(":")[1]), object_id(f), item["Quantity"],
                          item["Quality"], int(bundle), int(slot)))
    given = re.findall(r"^CHECK player (\d+) donated \(O\)(\d+) x(\d+) grade (\d+) to (\d+)/(\d+)$", client, re.M)
    check([tuple(map(int, d)) for d in given] == donations, f"Client and server donations differ in {case}")
    payments = {"vault-first": (23, 24), "vault-last": (25, 26)}.get(case, ())
    vault = re.findall(r"^VAULT (\d+) player (\d+) charge (\d+) balance \d+$", client, re.M)
    check([tuple(map(int, v)) for v in vault] == [(n, 1 if n < 25 else 2, center.VAULT[n]) for n in payments],
          f"Vault mismatch in {case}")
    fare = 0
    if case in RIDES:
        origin, destination, out, back, fare = RIDES[case]
        for player in (1, 2):
            for source, target, position in ((origin, destination, out), (destination, origin, back)):
                check(server.splitlines().count(f"Player {player}: {source} -> {target} ({position})") == 1,
                      f"Missing or repeated ride for {player} to {target}")
        paid = before["Gold"].get("0", 0) - 2 * fare
        arrivals = re.findall(r"^(?:BUS|FERRY) (\w+) .* gold (\d+)$", client, re.M)
        check(arrivals == [(destination, str(paid)), (origin, str(paid))], f"Incorrect fare or paid return in {case}")
    debit = sum(paid for _, _, _, paid in purchases) + sum(center.VAULT[n] for n in payments) + 2 * fare
    edits = len(purchases) + len(sales) + len(payments) + (2 if fare else 0)
    check(after["Gold"].get("0", 0) == before["Gold"].get("0", 0) + revenue - debit and
          after["Version"] == before["Version"] + edits, f"Unexplained wallet change in {case}")


def audit_stops(folder, rows, require_menus=False, require_answers=False, *, deliveries=None, on_stop=None):
    require_menus = require_menus or require_answers
    saved = folder / "spring/world"
    previous = None
    interrupted = []
    builds = []
    notes = menus = prompts = answers = orders = visits = clicks = deposits = 0
    milestones = {}
    repairs = {}
    for i, row in enumerate(rows):
        case = row["case"]
        name = row.get("directory", case)
        check(re.fullmatch(r"[a-z0-9-]+", case) and re.fullmatch(case + r"(?:-retry-\d+)?", name),
              "Invalid checkpoint name")
        path = folder / name
        server = (path / "server.log").read_text()
        client = (path / "pair.log").read_text()
        prior = previous["Revision"] if previous else 1
        if "unchanged_after_interruption" in row:
            revision = row["unchanged_after_interruption"]
            logs = [p for p in folder.glob("*/server.log") if f"Shutdown saved revision {revision} (" in p.read_text()]
            check(len(logs) == 1 and revision > prior, "Missing interrupted login")
            login = checkpoint(saved, logs[0].read_text(), revision, prior,
                               archive=folder / "checkpoints", sha=row.get("interrupted_sha256"))
            check(login == dict(previous, Revision=revision), "Interrupted session changed gameplay")
            interrupted.append(revision)
            prior = revision
        # The short race reverses the two players again for each read-only return.
        first_order = i == 0 or case in ("race-confirm", "race-return")
        world = checkpoint(saved, server, row["revision"], prior, first=first_order,
                           archive=folder / "checkpoints", sha=row.get("stop_sha256"))
        check_history(rows[:i + 1], world)
        day = world["Calendar"]["DayId"]
        check(re.findall(r"^ASSEMBLY (\S+)$", client, re.M) == [row["client"]] and
              len(re.findall(r"^PASS loopback ", client, re.M)) == 1, f"Missing pair run for {case}")
        verify_nights(case, previous["Calendar"]["DayId"] if previous else 1, day, server, client)
        old = previous["ItemFlows"] if previous else []
        check(world["ItemFlows"][:len(old)] == old, f"Rewritten item history at {case}")
        changes = world["ItemFlows"][len(old):]
        account(case, client, server, previous["Wallet"] if previous else dict(Gold={}, Version=0),
                world["Wallet"], changes)
        if deliveries is not None:
            first_day = previous["Calendar"]["DayId"] if previous else 1
            deliveries.update(delivery_dates(client, first_day, changes))
        # Prior drivers sent a bin edit without the installed menu. Keep the
        # old counts separate even if a long run continued on a newer driver.
        if "bin_clicks" in row or re.search(r"^BIN ", client, re.M):
            count = check_bin_clicks(client, changes)
            check(count == row.get("bin_clicks", count), f"Shipping menu count changed in {case}")
            deposits += count
        orders += counter_orders(client, changes)
        clicks += checkouts(client, changes)
        answers += check_answers(case, client, require_answers)
        if require_menus:
            check_menus(case, day, client, changes)
        if case in ("spring-resume", "race-return") or case.endswith("-confirm"):
            check(world == dict(previous, Revision=world["Revision"]), f"Restart changed {case}")
        if case == "center-confirm":
            center.verify_center(world)
        if case in ("parts-confirm", "dock-repair", "ferry-open", "embark", "ferry-confirm"):
            center.verify_dock(world, donated=case != "parts-confirm",
                               open_for_travel=case in ("ferry-open", "embark", "ferry-confirm"),
                               sailed=case in ("embark", "ferry-confirm"))
        if case == "dock-repair":
            repairs = {object_id(f): f["Item"]["Quantity"] for f in changes}
            check(repairs == center.BOAT and len(changes) == 3, "Unexpected dock deliveries")
        if case in MILESTONES:
            check(case not in milestones, f"Repeated milestone {case}")
            milestones[case] = dict(day=day, time=world["Calendar"]["TimeOfDay"], revision=world["Revision"],
                                    gold=row["gold"], flows=row["flows"], slots=sum(map(len, row["slots"].values())),
                                    rooms=row["rooms"])
        build = row.get("build") or {}
        check(set(build) <= {"ValleyServer.Lan.dll", "ValleyServer.Standalone.dll"} and
              all(re.fullmatch("[a-f0-9]{64}", value) for value in build.values()), "Invalid build fingerprints")
        if not builds or builds[-1]["sha256"] != build:
            builds.append(dict(from_stage=i + 1, sha256=build))
        notes += len(re.findall(r"^NOTE [12] [0-5] \d+,\d+$", client, re.M))
        menus += len(re.findall(r"^MENU [12] room [0-5]$", client, re.M))
        visits += len(re.findall(r"^EVENT 112 player [12] day \d+ eligible once$", client, re.M))
        prompts += len(re.findall(r"^PROMPT [12] \w+ \d+,\d+ \w+$", client, re.M))
        if on_stop is not None:
            on_stop(path, case, world, client)
        previous = world
    sales = sum(bool(f.get("Retail")) for f in previous["ItemFlows"])
    shipments = sum(f["RuleReference"].startswith("shipping:") for f in previous["ItemFlows"])
    check(not require_menus or clicks == sales, "Missing shop menu checkouts")
    return previous, dict(milestones=milestones, builds=builds, interrupted_logins=interrupted,
                          native_note_actions=notes, native_note_menus=menus, native_wizard_checks=visits,
                          native_checkouts=clicks, purchases=sales, native_bin_clicks=deposits, shipments=shipments,
                          native_travel_prompts=prompts, native_travel_answers=answers, menus_verified=require_menus,
                          native_counter_orders=orders, dock_withdrawals=repairs)


def report(folder, *, require_menus=False, require_answers=False, materials=False):
    rows = [json.loads(line) for line in (folder / "journey.jsonl").read_text().splitlines()]
    check(rows and rows[-1]["case"] == "ferry-confirm", "The ordinary island journey is unfinished")
    deliveries = {} if materials else None
    world, evidence = audit_stops(folder, rows, require_menus, require_answers, deliveries=deliveries)
    check(tuple(evidence["milestones"]) == MILESTONES and world == read_snapshot(folder / "spring/world"),
          "Missing milestone, changed farm or stale evidence")
    check(str(uuid.UUID(world["WorldId"])) == world["WorldId"] and
          re.fullmatch(r"\d+\.\d+\.\d+\.\d+", rows[0]["client"]), "Invalid farm or client version")
    sales, goods = center.verify_ledger(world, ferry=True)
    if materials:
        evidence["materials"] = list(material_rows(world["ItemFlows"], deliveries))
        check(len(evidence["materials"]) == 106 + len(center.BOAT), "Incomplete material ledger")
    costs = dict.fromkeys(SHOPS, 0)
    for f in world["ItemFlows"]:
        if trade := f.get("Retail"):
            costs[trade["Shop"]] += trade["UnitPrice"] * trade["Quantity"]
    check(sum(costs.values()) == goods, "Unexpected shop")
    return dict(format=1, mode="headless-loopback", world=world["WorldId"], client=rows[0]["client"],
                readers=world["Restoration"]["Readers"], passengers=world["Restoration"]["BoatPassengers"],
                stages=len(rows), nights=sum(row["nights"] for row in rows), final_digest=rows[-1]["digest"],
                income=sales, spending=costs, vault=sum(center.VAULT.values()), bus=4 * 500, ferry=2 * 1000,
                balance=world["Wallet"]["Gold"]["0"], **evidence)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("evidence", type=Path, help="Completed --forage-journey island evidence directory")
    parser.add_argument("--require-menus", action="store_true",
                        help="Also match every wizard check, note menu, shop visit and travel prompt to the ledger")
    parser.add_argument("--require-answers", action="store_true",
                        help="Require all menu checks plus original fare, return and boat repair responses")
    parser.add_argument("--materials", action="store_true",
                        help="Write the verified bundle and dock material sources as CSV instead of the JSON summary")
    args = parser.parse_args()
    result = report(args.evidence, require_menus=args.require_menus,
                    require_answers=args.require_answers, materials=args.materials)
    if args.materials:
        rows = result["materials"]
        writer = csv.DictWriter(sys.stdout, fieldnames=list(rows[0]), lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)
    else:
        print(json.dumps(result, indent=2))
