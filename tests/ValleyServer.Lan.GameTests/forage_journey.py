"""Check the ordinary two-player route against saved server state after every clean stop."""
import json
import re

FORAGE_IDS = ((16, 18, 20, 22), (396, 398, 402), (404, 406, 408, 410), (412, 414, 416, 418))
STORY = {"spring-rest", "spring-rain", "spring-intro", "spring-scroll", "spring-wizard",
         "spring-donate", "spring-confirm"}
SEASONS = {"summer", "fall", "winter", "winter-confirm"}
SALES = {"spring-market", "income-start", "income"}
TRAVEL = {"vault-first", "vault-confirm", "vault-last", "bus-repair", "bus-trip", "bus-confirm"}
CASES = {"spring", "spring-resume"} | STORY | SEASONS | SALES | TRAVEL


def check(ok, description):
    if not ok:
        raise RuntimeError(description)


def exercise(output, scope, run_pair):
    """Use the same ordinary directory for every stage, including read-only rejoins."""
    saved = output / "spring/world"
    report = output / "journey.jsonl"
    previous_day = 1

    def stage_pair(case, repeat=None, days=1):
        nonlocal previous_day
        folder = output / (case if repeat is None else f"{case}-{repeat}")
        folder.mkdir()
        # No fixture generator, even when the published executable is under test.
        directory = None if case == "spring" else saved
        world = run_pair(folder, case, directory, days)
        world_id = world["WorldId"]
        if case != "spring":
            check(world_id == initial["WorldId"] and world["ItemFlows"][:4] == initial["ItemFlows"],
                  f"{case} changed farms or gathering history")
            if case in STORY or case in SEASONS or case == "spring-resume":
                check(world["Wallet"] == initial["Wallet"], f"{case} changed the initial wallet")
        state = world["Restoration"]
        client = (folder / "pair.log").read_text(errors="replace")
        server = (folder / "server.log").read_text(errors="replace")
        version, = re.findall(r"^ASSEMBLY (\S+)$", client, re.M)
        day = world["Calendar"]["DayId"]
        mornings = list(range(previous_day + 1, day + 1))
        started = re.findall(r"^Overnight sync day (\d+) for 2 players$", server, re.M)
        resumed = re.findall(r"^Day (\d+) resumed for 2 players$", server, re.M)
        received = re.findall(r"^MORNING (\d+)$", client, re.M)
        check(day >= previous_day and all(list(map(int, ids)) == mornings for ids in (started, resumed, received)),
              f"{case} skipped, duplicated or rolled back a two-player night")
        previous_day = day
        row = dict(case=folder.name, client=version, world=world_id, revision=world["Revision"], date=world["Calendar"],
                   town=world["Conditions"]["Regions"]["Town"]["Today"]["Kind"],
                   scrolls=state["ScrollDays"], readers=state["Readers"], slots=state["Slots"],
                   gold=world["Wallet"]["Gold"].get("0", 0), wallet_version=world["Wallet"]["Version"],
                   rooms=state["RestoredRooms"], nights=len(mornings),
                   locations=[p["ResumeLocationId"] for p in world["Players"]],
                   positions=[[p["ResumePosition"]["X"], p["ResumePosition"]["Y"]] for p in world["Players"]],
                   receipts=re.findall(r"^(?:SHIPPED|VAULT|BUS) .*", client, re.M),
                   flows=len(world["ItemFlows"]), flags=sorted(world["TeamFlags"]))
        with report.open("a") as stream:
            print(json.dumps(row, sort_keys=True), file=stream)
        return world

    def rejoin(case, prior):
        current = stage_pair(case)
        check(current["Revision"] > prior["Revision"] and
              current == dict(prior, Revision=current["Revision"]), f"{case} modified saved state")

    initial = stage_pair("spring")
    rejoin("spring-resume", initial)
    morning = stage_pair("spring-rest")
    check(morning["Calendar"]["DayId"] == 5, "Four votes and settlements required before town entry")
    while morning["Conditions"]["Regions"]["Town"]["Today"]["Kind"] in ("Rain", "Storm"):
        day = morning["Calendar"]["DayId"]
        check(day < 27, "No eligible spring morning for the introduction and the next day's invitation")
        morning = stage_pair("spring-rain", day)
        check(morning["Calendar"]["DayId"] == day + 1, "Rain delay must last one night")
    day = morning["Calendar"]["DayId"]
    opening = stage_pair("spring-intro")
    check(opening["Calendar"]["DayId"] == day and 800 <= opening["Calendar"]["TimeOfDay"] <= 1300,
          "Opening outside the town event window")
    scroll = stage_pair("spring-scroll")
    check(scroll["Restoration"]["ScrollDays"] == {"1": day, "2": day} and
          scroll["Calendar"]["DayId"] == day + (2 if day in (12, 23) else 1), "Invitation day")
    stage_pair("spring-wizard")
    donated = stage_pair("spring-donate")
    rejoin("spring-confirm", donated)
    if scope in ("year", "bus"):
        for season in ("summer", "fall", "winter"):
            next_day = stage_pair(season)
            check(next_day["ItemFlows"][:len(donated["ItemFlows"])] == donated["ItemFlows"] and
                  next_day["Restoration"]["ScrollDays"] == donated["Restoration"]["ScrollDays"],
                  f"{season} lost prior contributions or personal scrolls")
            donated = next_day
        rejoin("winter-confirm", donated)
    if scope == "bus":
        # No introduced balance. Sell each season's actual stacks in one
        # batch, taking the final ten spring days to cover two tickets.
        prior = donated
        for batch, days in enumerate((27, 28, 28, 28, 28, 10)):
            case = "income-start" if batch == 0 else "income"
            earned = stage_pair(case, batch, days)
            revenue = earned["LastSettlement"]["Economy"]["Revenue"]
            expected = prior["Wallet"]["Gold"].get("0", 0) + revenue
            check(earned["Calendar"]["DayId"] == prior["Calendar"]["DayId"] + days + int(batch == 0)
                  and earned["ItemFlows"][:len(prior["ItemFlows"])] == prior["ItemFlows"] and
                  earned["Restoration"] == prior["Restoration"] and
                  earned["Wallet"]["Gold"] == {"0": expected} and earned["Wallet"]["Version"] == batch + 1,
                  f"Revenue, prior contributions or calendar changed unexpectedly in shipment {batch}")
            prior = earned
        check(prior["Wallet"]["Gold"] == {"0": 43785}, "Insufficient or unexpected earned funds")
        partial = stage_pair("vault-first")
        rejoin("vault-confirm", partial)
        paid = stage_pair("vault-last")
        repaired = stage_pair("bus-repair")
        returned = stage_pair("bus-trip")
        rejoin("bus-confirm", returned)
        for state, gold, version, day in ((partial, 36285, 8, 235), (paid, 1285, 10, 235),
                                          (repaired, 1285, 10, 236), (returned, 285, 12, 236)):
            check(state["Wallet"]["Gold"] == {"0": gold} and state["Wallet"]["Version"] == version and
                  state["Calendar"]["DayId"] == day, "One debit per purchase, free return and a single repair night")
            check(state["ItemFlows"] == prior["ItemFlows"] and state["Restoration"]["ScrollDays"] ==
                  prior["Restoration"]["ScrollDays"], "Vault or travel changed the item ledger or reader history")
    print(f"PASS {scope} forage journey, two readers and {len(donated['Restoration']['Slots'])} seasonal bundles. "
          f"Evidence {report}", flush=True)


def validate(case, world, days):
    entities = world["Entities"]
    bags = {bag["Id"]: bag["Slots"] for bag in entities["Inventories"]}
    players = {p["Id"]: p for p in world["Players"]}
    if case in ("spring", "spring-resume"):
        check(world["Calendar"]["DayId"] == 1 and not world["Restoration"]["Slots"] and
              not world["TeamFlags"] and len(entities["Resources"]) == 11 and
              all(p["ResumeLocationId"] == "Mountain" and p["Skills"]["Foraging"]["Experience"] == 14
                  for p in players.values()), "Ordinary first day with four seasonal pickups")
        check(all(not any(s and s["DefinitionId"] == "wood" for s in bags[f"player:{i}"]) for i in (1, 2))
              and bags["chest:starter"][0]["Quantity"] == 25 and
              len(world["ItemFlows"]) == 4, "Storage and award count")
        for number, player, quality, loc in [(16, 1, 0, "Forest"), (18, 2, 0, "BusStop"),
                                             (20, 2, 1, "Mountain"), (22, 1, 0, "Backwoods")]:
            key = f"cc-{number}"
            item, = (s for s in bags[f"player:{player}"] if s and s["DefinitionId"] == key)
            flow, = (f for f in world["ItemFlows"] if f["Item"]["DefinitionId"] == key)
            check(item == flow["Item"] and item["Quality"] == quality and item["Quantity"] == 1 and
                  flow["Change"]["InventoryId"] == f"player:{player}" and
                  flow["RuleReference"].startswith(f"forage:{loc}:"), f"Source and quality of {key}")
    elif case in STORY:
        state = world["Restoration"]
        opened = case not in ("spring-rest", "spring-rain")
        read = case in ("spring-wizard", "spring-donate", "spring-confirm")
        donated = case in ("spring-donate", "spring-confirm")
        location = "Cabin" if not opened or case == "spring-scroll" else "Town"
        check(all(p["ResumeLocationId"] == location and p["Skills"]["Foraging"]["Experience"] == 14
                  for p in players.values()) and len(players) == 2, f"{case} roster and foraging skill")
        flags = world["TeamFlags"]
        check((not opened and not flags) or (opened and set(flags) == {"travel.community-center"} and
              flags["travel.community-center"]["Value"] == "open" and
              flags["travel.community-center"]["Source"] == "town-introduction"), "Ordinary travel progress")
        check(state["Readers"] == ([1, 2] if read else []) and
              state["Slots"] == ({"13": [0, 3, 1, 2]} if donated else {}) and not state["RestoredRooms"] and
              not state["Repairs"] and not state["FerryReady"], "Personal readers and shared offerings")
        check((len(state["ScrollDays"]) == 2 if read or case == "spring-scroll" else not state["ScrollDays"]) and
              len(world["ItemFlows"]) == (8 if donated else 4), "Unexpected scroll or item transaction")
        check(sorted(node["CreatedDayId"] for node in entities["Resources"]) == [1] * 11 + [2] * 4,
              "All four spring sites should replenish once on day two")
        for flow in world["ItemFlows"][:4]:
            item, change = flow["Item"], flow["Change"]
            current = bags[change["InventoryId"]][change["Slot"]]
            check(current == (None if donated else item), "Gathered stack changed while waiting for the Wizard")
            if donated:
                ingredient = (int(item["DefinitionId"].split("-")[1]) - 16) // 2
                spent, = (f for f in world["ItemFlows"][4:] if f["RuleReference"] == f"offering:13:{ingredient}")
                check(spent["Item"] == item and spent["Change"] == dict(change, Before=item, After=None),
                      f"Offering {ingredient} must consume exactly the item picked up, including quality")
    elif case in SEASONS:
        season = {"summer": 1, "fall": 2, "winter": 3, "winter-confirm": 3}[case]
        state = world["Restoration"]
        check(world["Calendar"]["DayId"] == 28 * season + 1 and world["Calendar"]["Season"] == season and
              set(world["TeamFlags"]) == {"travel.community-center"} and
              state["Readers"] == [1, 2] and not state["RestoredRooms"], "Season or unlocks")
        check(len(players) == 2 and all(p["ResumeLocationId"] == "Town" for p in players.values()) and
              len(entities["Resources"]) == 11 and all(r["CreatedDayId"] == 1 for r in entities["Resources"]),
              "Seasonal items only, untouched year-round sites")
        slots = {str(i + 13): list(range(len(items))) for i, items in enumerate(FORAGE_IDS[:season + 1])}
        check({k: sorted(v) for k, v in state["Slots"].items()} == slots, "Seasonal progress or unwanted payment")
        total = sum(map(len, slots.values()))
        check(len(world["ItemFlows"]) == total * 2 and state["Version"] == 4 + total,
              "Exactly one withdrawal per pickup")
        for s, bundle in enumerate(FORAGE_IDS[:season + 1]):
            for index, number in enumerate(bundle):
                found, spent = [f for f in world["ItemFlows"] if f["Item"]["DefinitionId"] == f"cc-{number}"]
                change = found["Change"]
                item = found["Item"]
                check(found["RuleReference"].startswith("forage:") and spent["RuleReference"] == f"offering:{13+s}:{index}"
                      and item["Quantity"] == 1 and item["Quality"] == int(number in (20, 396, 406, 414))
                      and spent["Item"] == item and spent["Change"] == dict(change, Before=item, After=None)
                     and bags[change["InventoryId"]][change["Slot"]] is None, f"Donation or quality of {number}")
    elif case in SALES:
        sold = world["LastSettlement"]["DayId"]
        units = 1 if case == "spring-market" else days
        season = (sold - 1) % 112 // 28
        prices = ((50, 30, 75, 40), (100, 80, 50), (40, 100, 90, 20), (70, 187, 100, 60))[season]
        products = {f"cc-{number}": price for number, price in zip(FORAGE_IDS[season], prices)}
        close = world["LastSettlement"]["Economy"]
        check(world["Calendar"]["DayId"] == sold + 1 and not world["Shipping"]["Pending"] and
              len(close["Shipments"]) == len(products) and not close["Losses"] and
              close["Revenue"] == units * sum(prices), "Daily shared shipment settlement")
        count_flows = len(products) * (units + 1)
        ledger = world["ItemFlows"][-count_flows:]
        for name, price in products.items():
            entry, = (s for s in close["Shipments"] if s["Item"]["DefinitionId"] == name)
            item = entry["Item"]
            owner = f"player:{entry['PlayerId']}"
            check(item["Quantity"] == units and item["Quality"] == int(name in ("cc-20", "cc-396", "cc-406", "cc-414"))
                  and entry["DayId"] == sold and entry["UnitPrice"] == price and entry["Value"] == price * units,
                  f"Bad price or quality for {name}")
            *gains, removal = [f for f in ledger if f["Item"]["DefinitionId"] == name]
            check(len(gains) == units and all(
                f["RuleReference"].startswith("forage:") and f["Change"]["InventoryId"] == owner and
                f["Item"] == dict(item, Quantity=1) and f["Change"]["After"] == dict(item, Quantity=i + 1)
                for i, f in enumerate(gains)), "Missing or duplicate pickup before shipment")
            check(removal["OperationId"] == entry["Id"] and removal["Item"] == item and
                  removal["RuleReference"] == f"shipping:{sold}" and removal["Change"]["InventoryId"] == owner and
                  removal["Change"]["After"] is None and bags[owner][removal["Change"]["Slot"]] is None,
                  "Shipment did not empty exactly one matching inventory stack")
        if case == "spring-market":
            check(sold == 1 and world["Wallet"]["Gold"] == {"0": 195} and world["Wallet"]["Version"] == 1 and
                  sorted(r["CreatedDayId"] for r in entities["Resources"]) == [1] * 11 + [2] * 4,
                  "Ordinary first shipment and next-day replenishment")
    elif case in TRAVEL:
        state = world["Restoration"]
        partial = case in ("vault-first", "vault-confirm")
        travelled = case in ("bus-trip", "bus-confirm")
        repaired = travelled or case == "bus-repair"
        expected = "BusStop" if travelled else "Cabin" if repaired else "Town"
        check(all(p["ResumeLocationId"] == expected for p in players.values()) and len(players) == 2 and
              state["Readers"] == [1, 2] and set(state["Slots"]) ==
              {"13", "14", "15", "16", "23", "24"} | (set() if partial else {"25", "26"}) and
              all(state["Slots"][str(i)] == [0] for i in range(23, 25 if partial else 27)),
              "Incorrect passengers, progress or payment count")
        check(state["RestoredRooms"] == ([4] if repaired else []) and
              set(world["TeamFlags"]) == ({"travel.community-center", "travel.bus"} if repaired
                                           else {"travel.community-center"}) and
              (not repaired or world["TeamFlags"]["travel.bus"]["Source"] == "vault"), "Early or missing bus")
        if travelled:
            check(all(p["ResumePosition"]["X"] == 22 and p["ResumePosition"]["Y"] == 10.25
                      for p in players.values()), "Bus return landing")
