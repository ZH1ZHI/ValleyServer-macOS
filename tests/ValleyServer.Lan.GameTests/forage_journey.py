"""Check the ordinary two-player route against saved server state after every clean stop."""
import json
import re

from farm_snapshot import archive_stop, check, digest

FORAGE_IDS = ((16, 18, 20, 22), (396, 398, 402), (404, 406, 408, 410), (412, 414, 416, 418))
CRAFT_SITES = {
    ("Woods", 54, 14): (709, 2, None), ("Woods", 52, 16): (257, 1, 0), ("Woods", 53, 13): (420, 1, 1),
    ("Mine", 17, 10): (78, 1, None), ("Desert", 16, 31): (88, 1, None), ("Desert", 20, 31): (90, 1, None),
}
FARM_SITES = {
    ("Railroad", 27, 58): ("seed-CarrotSeeds", 2, 0),
    ("Railroad", 28, 58): ("seed-SummerSquashSeeds", 2, 1),
    ("Railroad", 30, 58): ("seed-BroccoliSeeds", 2, 2),
    ("Railroad", 31, 58): ("seed-PowdermelonSeeds", 2, 3),
    ("Railroad", 29, 56): (330, 2, None), ("Forest", 72, 4): (770, 1, None),
    ("Forest", 70, 5): (92, 5, None), ("IslandSouth", 19, 29): (881, 2, None),
    ("IslandSouth", 22, 29): (851, 1, None), ("IslandSouth", 24, 27): (852, 1, None),
    ("IslandSouth", 18, 27): (719, 5, None),
}
WOODLOT_SITES = {
    ("Forest", 68, 6): ("wild-309", 1, None), ("Forest", 70, 6): ("wild-310", 1, None),
    ("Forest", 72, 6): ("wild-311", 1, None),
}
MINE_SITES = {
    ("UndergroundMine1", 9, 5): (80, 1, None), ("UndergroundMine1", 8, 7): (86, 1, None),
    ("UndergroundMine2", 7, 6): (84, 1, None), ("UndergroundMine2", 8, 7): (82, 1, None),
    ("UndergroundMine2", 9, 6): (62, 1, None), ("UndergroundMine2", 10, 7): (536, 1, None),
}
STORY = {"spring-rest", "spring-rain", "spring-intro", "spring-scroll", "spring-wizard",
         "spring-donate", "spring-confirm"}
SEASONS = {"summer", "fall", "winter", "winter-confirm"}
SALES = {"capital-start", "capital", "spring-market", "income-start", "income", "summer-funds",
         "fall-funds", "gold-funds", "desert-funds", "rod-funds", "ranch-funds"}
TRAVEL = {"vault-first", "vault-confirm", "vault-last", "bus-repair", "bus-trip", "bus-confirm"}
PANTRY = {"spring-sow", "spring-harvest", "pantry-confirm"}
CROPS = {f"{season}-{task}" for season in ("summer", "fall", "gold") for task in ("shop", "crops", "harvest")}
CROPS.add("crops-confirm")
CRAFTS = {"desert-harvest", "construction", "timber-confirm", "construction-confirm", "finish-crafts", "crafts-confirm"}
LAKE = {"lake-funds", "lake-shop", "lake-spring", "lake-partial", "lake-summer", "lake-confirm"}
CART = {"cart-funds", "cart-buy", "cart-confirm", "cart-reset"}
MINERALS = {"mine-start", "mine-confirm", "mine-refresh", "mine-return", "mine-offer"}
EXTENSIONS = {"capital", "center", "island"}
ROD = {"rod-shop", "rod-confirm", "rod-catch", "catch-confirm", "catch-stack", "stack-confirm"}
RANCH = {"ranch-shop", "ranch-confirm"}
RACE = {"race-start", "race-confirm", "race-refresh", "race-return"}
COOP = {"coop-store", "coop-build", "coop-ready", "coop-stock", "coop-care", "coop-confirm"}
WELL = {"well-build", "well-ready", "well-confirm"}
CASES = ({"spring", "spring-resume", "capital-confirm"} | COOP | WELL | MINERALS | CART | LAKE | ROD | RANCH | RACE |
         STORY | SEASONS | SALES | TRAVEL | PANTRY | CROPS | CRAFTS)


def check_unpicked_materials(world):
    """Unvisited outdoor and mine sites keep their own seasons and creation dates."""
    supplies = {**CRAFT_SITES, **MINE_SITES, **FARM_SITES, **WOODLOT_SITES}
    calendar = world["Calendar"]
    start = calendar["DayId"] - calendar["Day"] + 1
    expected = {key: 1 if season is None else start for key, (_, _, season) in supplies.items()
                if season is None or season == calendar["Season"]}
    sites = {(land["Id"], site["Tile"]["X"], site["Tile"]["Y"]): site for land in world["Locations"]
             for site in land.get("ForageSites", [])}
    for key, (number, amount, season) in supplies.items():
        site = sites[key]
        material = number if isinstance(number, str) else f"cc-{number}"
        check(site.get("Season") == season and site.get("ForagingExperience", 0) == (0 if key in FARM_SITES else 7) and
              site["Reward"] == dict(DefinitionId=material, Quality=0, Quantity=amount, Instance=None),
              f"Wrong material site {key}")
    other = []
    for node in world["Entities"]["Resources"]:
        key = node["LocationId"], node["Position"]["X"], node["Position"]["Y"]
        if key in supplies:
            check(node["CreatedDayId"] == expected.pop(key, None), f"Unexpected material or date {key}")
        else:
            other.append(node)
    check(not expected, f"Missing material sites {expected}")
    return other


def check_history(rows, world):
    check(rows and rows[0]["case"] == "spring" and rows[0]["date"]["DayId"] == 1,
          "Expected an ordinary spring journey")
    prior_day, prior_revision = 1, -1
    for row in rows:
        day = row["date"]["DayId"]
        check(row["world"] == world["WorldId"] and row["revision"] > prior_revision and
              day >= prior_day and row["nights"] == day - prior_day and row["client"] == rows[0]["client"],
              "Journey changed farms or clients or skipped a checkpoint")
        prior_day, prior_revision = day, row["revision"]
    last = rows[-1]
    check(last["revision"] == world["Revision"] and last["date"] == world["Calendar"] and
          last["flows"] == len(world["ItemFlows"]) and last["slots"] == world["Restoration"]["Slots"] and
          last["gold"] == world["Wallet"]["Gold"].get("0", 0) and
          last["wallet_version"] == world["Wallet"]["Version"] and
          last["rooms"] == world["Restoration"]["RestoredRooms"] and
          last["readers"] == world["Restoration"]["Readers"] and
          last["scrolls"] == world["Restoration"]["ScrollDays"] and
          ("digest" not in last or last["digest"] == digest(world)),
          "Continuation requires an unchanged ordinary world and complete nightly history")


def resume_checkpoint(rows, current, previous):
    if rows and current["Revision"] != rows[-1]["revision"]:
        # A failed login-only step may have committed a newer revision. Keep
        # its log and accept only byte-equivalent game state after decoding.
        check(previous is not None and current["Revision"] > previous["Revision"] and
              current == dict(previous, Revision=current["Revision"]),
              "An incomplete stage changed game state, keep the evidence and stop")
        check_history(rows, previous)
        return current["Revision"]
    check_history(rows, current)
    return None


def verify_nights(case, previous_day, day, server, client):
    mornings = list(range(previous_day + 1, day + 1))
    started = re.findall(r"^Overnight sync day (\d+) for 2 players$", server, re.M)
    resumed = re.findall(r"^Day (\d+) resumed for 2 players$", server, re.M)
    received = re.findall(r"^MORNING (\d+)$", client, re.M)
    check(day >= previous_day and all(list(map(int, ids)) == mornings for ids in (started, resumed, received)),
          f"{case} skipped, duplicated or rolled back a two-player night")
    return len(mornings)


def check_bin_clicks(client, flows):
    """Each original shipping menu click must have one corresponding saved withdrawal."""
    actual = re.findall(r"^BIN (.*)$", client, re.M)
    expected = []
    for flow in flows:
        if not flow["RuleReference"].startswith("shipping:"):
            continue
        change, item = flow["Change"], flow["Item"]
        player = change["InventoryId"].removeprefix("player:")
        product = item["DefinitionId"].removeprefix("cc-")
        day = flow["RuleReference"].split(":")[1]
        check(flow["Kind"] == 1 and change["After"] is None, "Expected a whole stack to ship")
        expected.append(f"{player} day {day} slot {change['Slot']} (O){product} x{item['Quantity']} grade {item['Quality']}")
    check(actual == expected, "Shipping menu and saved withdrawals differ")
    return len(actual)


def exercise(output, scope, run_pair, resume=None, build=None):
    """Use the same ordinary directory for every stage, including read-only rejoins."""
    saved = output / "spring/world"
    report = output / "journey.jsonl"
    archive = output / "checkpoints"
    previous_day = 1
    previous_flows = 0
    interrupted_revision = None
    target = scope
    if scope in EXTENSIONS:
        scope = "crafts"

    def stage_pair(case, repeat=None, days=1):
        nonlocal previous_day, previous_flows, interrupted_revision
        name = case if repeat is None else f"{case}-{repeat}"
        folder = output / name
        retry = 0
        while folder.exists():
            check(resume is not None, "Expected a fresh journey directory")
            retry += 1
            folder = output / f"{name}-retry-{retry}"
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
        bin_clicks = check_bin_clicks(client, world["ItemFlows"][previous_flows:])
        previous_flows = len(world["ItemFlows"])
        nights = verify_nights(case, previous_day, day, server, client)
        previous_day = day
        row = dict(case=name, client=version, world=world_id, revision=world["Revision"], date=world["Calendar"],
                   build=build, digest=digest(world), bin_clicks=bin_clicks,
                   pending=re.findall(r"^PENDING .*", client, re.M),
                   town=world["Conditions"]["Regions"]["Town"]["Today"]["Kind"],
                   scrolls=state["ScrollDays"], readers=state["Readers"], slots=state["Slots"],
                   gold=world["Wallet"]["Gold"].get("0", 0), wallet_version=world["Wallet"]["Version"],
                   rooms=state["RestoredRooms"], nights=nights, repairs=state["Repairs"],
                   ferry=state["FerryReady"], passengers=state["BoatPassengers"],
                   locations=[p["ResumeLocationId"] for p in world["Players"]],
                   positions=[[p["ResumePosition"]["X"], p["ResumePosition"]["Y"]] for p in world["Players"]],
                   receipts=re.findall(r"^(?:BIN|SHIPPED|VAULT|BUS|PURCHASE|CARPENTER|CHECK well refill|CHECK wet soil,|"
                                       r"PLANT|HARVEST|CATCH|CART|COUNTER|CHECKOUT|NOTE|MENU|EVENT|"
                                       r"RACE|DOCK|PROMPT|ANSWER|FERRY|REMAINING|CHECK player \d+ (?:donated|collected)) .*",
                                       client, re.M),
                   flows=len(world["ItemFlows"]), flags=sorted(world["TeamFlags"]))
        row["stop_sha256"] = archive_stop(saved, archive, world)
        if retry:
            row["directory"] = folder.name
        if interrupted_revision is not None:
            row["unchanged_after_interruption"] = interrupted_revision
            row["interrupted_sha256"] = interrupted_sha
            interrupted_revision = None
        with report.open("a") as stream:
            print(json.dumps(row, sort_keys=True), file=stream)
        return world

    def rejoin(case, prior):
        current = stage_pair(case)
        check(current["Revision"] > prior["Revision"] and
              current == dict(prior, Revision=current["Revision"]), f"{case} modified saved state")

    if resume is not None:
        rows = [json.loads(line) for line in report.read_text().splitlines()]
        resume, previous = resume
        interrupted_revision = resume_checkpoint(rows, resume, previous)
        if interrupted_revision is not None:
            interrupted_sha = archive_stop(saved, archive, resume)
            print(f"Previous interrupted session changed only revision to {interrupted_revision}", flush=True)
        previous_day = resume["Calendar"]["DayId"]
        previous_flows = len(resume["ItemFlows"])
        initial = dict(WorldId=resume["WorldId"], ItemFlows=resume["ItemFlows"][:4])
        checkpoint = rows[-1]["case"]
        # A seasonal shipment can fund the first purchases, advance to
        # fall for wheat, or top up the island budget after all six rooms.
        if re.fullmatch(r"capital-\d+", checkpoint):
            checkpoint = next((row["case"] for row in reversed(rows)
                               if row["case"] in ("center-confirm", "capital-confirm")), checkpoint)
        return extend(target, checkpoint, resume, stage_pair, rejoin)

    initial = stage_pair("spring")
    rejoin("spring-resume", initial)
    if scope in ("coop", "well"):
        stage_pair("spring-market")
        stage_pair("ranch-funds")
        stage_pair("income", 0, days=25)
        earned = stage_pair("income", 1, days=21)
        check(earned["Calendar"]["DayId"] == 50 and earned["Wallet"]["Gold"] == {"0": 10290},
              "Expected 49 days of shared spring and summer sales")
        prior = earned
        phases = ("well-build", "well-ready") if scope == "well" else ("coop-build", "coop-ready", "coop-stock", "coop-care")
        for phase in ("coop-store", *phases):
            current = stage_pair(phase)
            count = len(prior["ItemFlows"])
            check(current["Restoration"] == prior["Restoration"] and current["ItemFlows"][:count] == prior["ItemFlows"],
                  "Ranch changed earlier progress")
            added = current["ItemFlows"][count:]
            if phase == "well-build":
                check_well_cost(added, current["Entities"]["Buildings"][0]["Id"])
            elif phase == "coop-build":
                check_coop_cost(added, current["Entities"]["Buildings"][0]["Id"])
            elif phase == "coop-stock":
                check(len(added) == 1 and added[0]["Item"]["DefinitionId"] == "cc-178" and
                      added[0]["Change"]["InventoryId"] == "player:2" and added[0]["Item"]["Quantity"] == 5
                      and added[0]["Retail"]["UnitPrice"] == 50, "Expected one hay purchase by player 2")
            elif phase == "coop-care":
                check_egg_sale(added, current["LastSettlement"]["Economy"]["Revenue"],
                               current["Entities"]["Animals"][0]["Kind"])
            else:
                check(not added, "Unexpected charge or item during storage or construction")
            prior = current
        if scope == "well":
            rejoin("well-confirm", prior)
            print(f"PASS ordinary well, partial stone debit, two nights across restart and 7790g. Evidence {report}", flush=True)
            return
        rejoin("coop-confirm", prior)
        print(f"PASS ordinary coop, three feeds by player 2, one egg shipped by player 1 and 390g after restart. Evidence {report}", flush=True)
        return
    if scope == "race":
        market = stage_pair("spring-market")
        picked = stage_pair("race-start")
        rejoin("race-confirm", picked)
        refreshed = stage_pair("race-refresh")
        rejoin("race-return", refreshed)
        check(market["ItemFlows"] == picked["ItemFlows"][:-1] and
              refreshed["ItemFlows"][:-1] == picked["ItemFlows"] and
              market["Wallet"] == picked["Wallet"] == refreshed["Wallet"], "Race changed an earlier award or payment")
        print(f"PASS contested silver leek, restart, next-day pickup and rejoin. Evidence {report}", flush=True)
        return
    if scope == "minerals":
        market = stage_pair("spring-market")
        found = stage_pair("mine-start")
        rejoin("mine-confirm", found)
        refreshed = stage_pair("mine-refresh")
        rejoin("mine-return", refreshed)
        check(market["ItemFlows"] == found["ItemFlows"][:-6] and
              refreshed["ItemFlows"] == found["ItemFlows"] and
              market["Wallet"] == found["Wallet"] == refreshed["Wallet"] and
              refreshed["Calendar"]["DayId"] == 3, "Unexpected payment or mineral award")
        print(f"PASS six mine collectibles, ladder, reset and reverse-order login. Evidence {report}", flush=True)
        return
    if scope == "cart":
        stage_pair("spring-market")
        funds = stage_pair("cart-funds")
        bought = stage_pair("cart-buy")
        check(bought["ItemFlows"][:-1] == funds["ItemFlows"] and
              bought["Wallet"]["Version"] == funds["Wallet"]["Version"] + 1, "Extra cart debit or reward")
        rejoin("cart-confirm", bought)
        sold, = re.findall(r"^CART (\S+) stock (\d+) price (\d+) left (\d+)$",
                           (output / "cart-buy/pair.log").read_text(), re.M)
        item, stock, price, left = sold
        check(int(stock) == int(left) + 1 and
              f"REMAINING {item} price {price} left {left}" in (output / "cart-confirm/pair.log").read_text() and
              bought["ItemFlows"][-1]["Retail"]["UnitPrice"] == int(price), "Stock or price changed on rejoin")
        reset = stage_pair("cart-reset")
        check(reset["ItemFlows"] == bought["ItemFlows"] and reset["Wallet"] == bought["Wallet"],
              "Overnight cart duplicate or rollback")
        print(f"PASS traveling cart purchase, shared quantity and overnight refresh. Evidence {report}", flush=True)
        return
    if scope in ("ranch", "fishing"):
        stage_pair("spring-market")
        if scope == "ranch":
            funds = stage_pair("ranch-funds")
            bought = stage_pair("ranch-shop")
            check(bought["ItemFlows"][:-1] == funds["ItemFlows"] and
                  bought["Restoration"] == funds["Restoration"], "Unexpected ranch payment or advance")
            rejoin("ranch-confirm", bought)
            print(f"PASS ranch supplies, 10 hay after restart, 85g remaining. Evidence {report}", flush=True)
            return
        funds = stage_pair("rod-funds")
        bought = stage_pair("rod-shop")
        check(bought["ItemFlows"][:-1] == funds["ItemFlows"], "Earlier sales changed during fishing trip")
        rejoin("rod-confirm", bought)
        caught = stage_pair("rod-catch")
        check(caught["ItemFlows"][:-1] == bought["ItemFlows"], "Unexpected extra fishing award")
        rejoin("catch-confirm", caught)
        stacked = stage_pair("catch-stack")
        check(stacked["ItemFlows"][:-1] == caught["ItemFlows"], "Unexpected extra award on stacking")
        rejoin("stack-confirm", stacked)
        print(f"PASS fishing trip, bamboo pole, sardine stack and record. Evidence {report}", flush=True)
        return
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
    if scope == "lake":
        funds = stage_pair("lake-funds")
        bought = stage_pair("lake-shop")
        first = stage_pair("lake-spring")
        rejoin("lake-partial", first)
        last = stage_pair("lake-summer")
        rejoin("lake-confirm", last)
        check(all(w["Calendar"]["DayId"] == donated["Calendar"]["DayId"] + 4 for w in (funds, bought, first)),
              "Road to Fish Shop or first two catches skipped a day")
        for before, after, count in ((donated, funds, 16), (funds, bought, 1), (bought, first, 4), (first, last, 4)):
            check(after["ItemFlows"][:-count] == before["ItemFlows"] and
                  after["Restoration"]["ScrollDays"] == before["Restoration"]["ScrollDays"] and
                  after["Restoration"]["Slots"]["13"] == donated["Restoration"]["Slots"]["13"],
                  "Lake journey lost prior history or granted unexpected items")
    if scope in ("year", "bus", "pantry", "crops", "crafts"):
        for season in ("summer", "fall", "winter"):
            next_day = stage_pair(season)
            check(next_day["ItemFlows"][:len(donated["ItemFlows"])] == donated["ItemFlows"] and
                  next_day["Restoration"]["ScrollDays"] == donated["Restoration"]["ScrollDays"],
                  f"{season} lost prior contributions or personal scrolls")
            donated = next_day
        rejoin("winter-confirm", donated)
    if scope in ("bus", "pantry", "crops", "crafts"):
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
    if scope in ("pantry", "crops", "crafts"):
        planted = stage_pair("spring-sow")
        harvested = stage_pair("spring-harvest")
        rejoin("pantry-confirm", harvested)
        check(planted["ItemFlows"][:-8] == returned["ItemFlows"] and
              harvested["ItemFlows"][:-6] == planted["ItemFlows"], "Spring crop history changed")
    if scope in ("crops", "crafts"):
        prior = harvested
        for name in ("summer", "fall", "gold"):
            for task in ("funds", "shop", "crops", "harvest"):
                case = f"{name}-{task}"
                current = stage_pair(case)
                before = len(prior["ItemFlows"])
                check(current["ItemFlows"][:before] == prior["ItemFlows"] and
                      current["Restoration"]["ScrollDays"] == prior["Restoration"]["ScrollDays"] and
                      all(set(values).issubset(current["Restoration"]["Slots"][key])
                          for key, values in prior["Restoration"]["Slots"].items()), f"{case} lost prior progress")
                if task != "harvest":
                    check(current["Restoration"] == prior["Restoration"], f"{case} granted free credit")
                if case == "fall-funds":
                    surplus = current["ItemFlows"][before]
                    check(surplus["RuleReference"] == "shipping:273" and
                          surplus["Item"] == dict(DefinitionId="cc-258", Quantity=2, Quality=0, Instance=None)
                          and surplus["Change"]["InventoryId"] == "player:2" and
                          surplus["Change"]["After"] is None, "Missing two surplus blueberries")
                prior = current
        rejoin("crops-confirm", prior)
    if scope == "timber":
        built = stage_pair("construction")
        start = donated["Calendar"]["DayId"]
        check(built["Calendar"]["DayId"] == start + 15 + int(start == 6) and
              built["ItemFlows"][:-83] == donated["ItemFlows"] and built["Wallet"] == initial["Wallet"],
              "Unexpected early construction dates, spending or material count")
        rejoin("timber-confirm", built)
    if scope == "crafts":
        funded = stage_pair("desert-funds")
        desert = stage_pair("desert-harvest")
        built = stage_pair("construction")
        rejoin("construction-confirm", built)
        finished = stage_pair("finish-crafts")
        rejoin("crafts-confirm", finished)
        for before, after, count in ((prior, funded, 24), (funded, desert, 4), (desert, built, 83), (built, finished, 2)):
            check(after["ItemFlows"][:-count] == before["ItemFlows"] and
                  after["Restoration"]["ScrollDays"] == before["Restoration"]["ScrollDays"] and
                  all(set(v).issubset(after["Restoration"]["Slots"][k]) for k, v in before["Restoration"]["Slots"].items()),
                  "Lost prior progress or unexpected payment during the Crafts Room journey")
    if target in EXTENSIONS:
        return extend(target, "crafts-confirm", finished, stage_pair, rejoin)
    print(f"PASS {scope} forage journey, two readers and {len(donated['Restoration']['Slots'])} seasonal bundles. "
          f"Evidence {report}", flush=True)


def validate_garden(case, world):
    """Check the ordinary shop, payment and offering receipts against persisted stacks."""
    if case == "crops-confirm":
        case = "gold-harvest"
    season, step = case.split("-")
    planted, harvested, balance, version, products, gold, slot = {
        "summer": (260, 273, 365, 20, [256, 260, 258, 254], "cc-254", 1),
        "fall": (281, 295, 95, 29, [270, 272, 276, 280], "cc-276", 2),
        "gold": (337, 341, 179, 31, [], "turnip", 0),
    }[season]
    state = world["Restoration"]
    day = harvested if step == "harvest" else planted
    check(world["Calendar"]["DayId"] == day and world["Wallet"]["Gold"] == {"0": balance} and
          world["Wallet"]["Version"] == version and not world["Shipping"]["Pending"],
          f"{case} wrong date, payment or shipping balance")
    check(len(world["Players"]) == 2 and all(p["ResumeLocationId"] == ("Cabin" if step == "crops" else "Town")
          for p in world["Players"]), f"{case} unexpected saved position")
    check(state["Readers"] == [1, 2] and state["RestoredRooms"] == [4] and not state["Repairs"] and
          not state["BoatPassengers"] and not state["FerryReady"] and
          set(world["TeamFlags"]) == {"travel.community-center", "travel.bus"}, f"{case} early unlock")
    ledger = world["ItemFlows"]
    if step == "shop":
        purchases = world["Shop"]["Purchases"]
        expected = {
            "summer": [(1, "seed-479", 6), (2, "seed-480", 1), (2, "seed-481", 1), (2, "seed-482", 1)],
            "fall": [(1, "seed-490", 6), (2, "seed-487", 1), (2, "seed-488", 1), (2, "seed-492", 1),
                     (1, "retaining-soil", 2), (2, "retaining-soil", 2)],
            "gold": [],
        }[season] + [(1, "quality-fertilizer", 5)]
        check(sorted((p["PlayerId"], p["ItemId"], p["Quantity"]) for p in purchases) == sorted(expected) and
              {p["GrantId"] for p in purchases} == {f["OperationId"] for f in ledger[-len(expected):]},
              f"{case} purchases are missing, duplicated or unaccounted for")
        return
    soil = [t for t in world["Entities"]["Soil"] if t["TilledDayId"] == planted]
    check(len(soil) == len(products) + 5 and all(t["LocationId"] == "Farm" for t in soil),
          f"{case} wrong garden size")
    if step == "crops":
        inputs = {f["OperationId"]: f["Item"]["DefinitionId"] for f in ledger[-2 * len(soil):]}
        for tile in soil:
            crop, fertilizer = tile["Crop"], tile["Fertilizer"]
            check(tile["IsWet"] and crop["PlantedDayId"] == planted and not crop["GrowthDays"] and
                  inputs.pop(crop["ConsumptionId"]) == crop["SeedId"] and
                  inputs.pop(fertilizer["ConsumptionId"]) == fertilizer["ItemId"], f"{case} unpaid input")
        check(not inputs and sum(t["Fertilizer"]["ItemId"] == "quality-fertilizer" and
              t["Crop"]["CropId"] == gold for t in soil) == 5 and sorted(t["Crop"]["CropId"] for t in soil
              if t["Fertilizer"]["ItemId"] == "retaining-soil") == sorted(f"cc-{i}" for i in products),
              f"{case} wrong fertilizer or product")
        return
    quality_slots = {"summer": [1], "fall": [1, 2], "gold": [0, 1, 2]}[season]
    check(sorted(state["Slots"]["3"]) == quality_slots, f"{case} invalid quality crop selection")
    for number in range({"summer": 2, "fall": 3, "gold": 3}[season]):
        check(sorted(state["Slots"][str(number)]) == [0, 1, 2, 3], f"{case} incomplete bundle {number}")
    history = ledger[-(len(soil) + len(products) + 1):]
    harvests = history[:len(soil)]
    actual = sorted((f["Item"]["DefinitionId"], f["Item"]["Quantity"], f["Item"]["Quality"]) for f in harvests)
    check(all(f["RuleReference"].startswith("harvest:Farm:") for f in harvests) and
          actual == sorted([(gold, 1, 2)] * 5 + [(f"cc-{i}", 3 if i == 258 else 1, 0) for i in products]),
          f"{case} harvest count or quality")
    spent = history[len(soil):]
    expected = [(f"offering:{slot}:{k}", f"cc-{n}", 1, 0) for k, n in enumerate(products)]
    expected.append((f"offering:3:{slot}", gold, 5, 2))
    check(sorted((f["RuleReference"], f["Item"]["DefinitionId"], f["Item"]["Quantity"], f["Item"]["Quality"])
                 for f in spent) == sorted(expected), f"{case} unexpected donation")
    for f in spent:
        item, change = f["Item"], f["Change"]
        surplus = item["DefinitionId"] == "cc-258"
        check(change["Before"] == (dict(item, Quantity=3) if surplus else item) and
              change["After"] == (dict(item, Quantity=2) if surplus else None), f"{case} unexpected leftovers")
    if season == "gold":
        check(set(state["Slots"]) == set(map(str, (0, 1, 2, 3, 13, 14, 15, 16, 23, 24, 25, 26))),
              "Unexpected additional bundle credit")


def check_well_cost(flows, building):
    check(len(flows) == 2 and all(f["Item"]["DefinitionId"] == "stone" and f["Item"]["Quantity"] == 75 and
                                 f["Change"]["InventoryId"] == "player:1" for f in flows),
          "Expected one stone purchase and one building payment")
    buy, paid = flows
    check(buy["Kind"] == 0 and buy["Retail"]["UnitPrice"] == 20 and
          buy["Change"]["Slot"] == paid["Change"]["Slot"] and
          (buy["Change"]["After"] or {}).get("Quantity") == 80 and
          paid["Kind"] == 1 and paid["RuleReference"] == f"build:{building.replace('-', '')}:1" and
          (paid["Change"]["After"] or {}).get("Quantity") == 5, "Incorrect well cost or remaining stone")


def check_coop_cost(flows, building):
    # Five stones were in the first player's starting inventory. Both
    # purchases and construction span six backpack slots.
    check(len(flows) == 12 and all(f["Change"]["InventoryId"] == "player:1" for f in flows),
          "Expected two material orders and a six-slot payment")
    for item, price, purchased, spent in (("wood", 10, [3, 99, 99, 99], [3, 99, 99, 99]),
                                         ("stone", 20, [1, 94], [1, 99])):
        buys = [f for f in flows[:6] if f["Item"]["DefinitionId"] == item]
        paid = [f for f in flows[6:] if f["Item"]["DefinitionId"] == item]
        check(sorted(f["Item"]["Quantity"] for f in buys) == purchased and
              sorted(f["Item"]["Quantity"] for f in paid) == spent and
              all(f["Kind"] == 0 and f["Retail"]["UnitPrice"] == price for f in buys) and
              all(f["Kind"] == 1 and f["RuleReference"] == f"build:{building.replace('-', '')}:1" and
                  f["Change"]["After"] is None for f in paid), f"Carpenter order or building debit for {item}")


def check_egg_sale(flows, revenue, kind=2):
    egg = {2: "cc-176", 3: "cc-180"}.get(kind)
    entries = [(f["Change"]["InventoryId"], f["RuleReference"], f["Item"]["DefinitionId"],
                f["Kind"], f["Item"]["Quantity"], f["Item"]["Quality"]) for f in flows]
    check(entries == [("player:2", "feed", "cc-178", 1, 1, 0)] * 3 +
          [("player:1", "animal:produce", egg, 0, 1, 0), ("player:1", "shipping:56", egg, 1, 1, 0)]
          and revenue == 50, "Hay, egg or shipping ledger changed")


def validate_coop(case, world):
    day, gold, version, location = {
        "coop-store": (50, 10290, 4, "ScienceHouse"), "coop-build": (50, 1390, 7, "Cabin"),
        "coop-ready": (53, 1390, 7, "AnimalShop"), "coop-stock": (53, 340, 9, "Cabin"),
        "coop-care": (57, 390, 10, "Cabin"), "coop-confirm": (57, 390, 10, "Cabin"),
    }[case]
    check(world["Calendar"]["DayId"] == day and world["Wallet"]["Gold"] == {"0": gold} and
          world["Wallet"]["Version"] == version and len(world["Players"]) == 2 and
          all(p["ResumeLocationId"] == location for p in world["Players"]), f"Ranch day, price or position at {case}")
    buildings, animals = world["Entities"]["Buildings"], world["Entities"]["Animals"]
    if case == "coop-store":
        check(not buildings and not animals, "Expected an empty site")
        return
    building, = buildings
    check(building["Kind"] == 4 and (building["Origin"]["X"], building["Origin"]["Y"]) == (60, 40), "Coop site")
    if case == "coop-build":
        check(building["Project"] == dict(StartedDayId=50, Paid=4000, DaysLeft=3) and
              not building["RoomId"] and not animals, "Unexpected construction project")
        return
    check(building["Level"] == 1 and building["Project"] is None and building["RoomId"] and
          any(m["Id"] == building["RoomId"] for m in world["Locations"]), "Missing completed coop")
    if case == "coop-ready":
        check(not animals, "No chicken before purchase")
        return
    bird, = animals
    check(bird["Kind"] in (2, 3) and bird["OwnerId"] == 1 and bird["HomeId"] == building["Id"] and
          bird["BornDayId"] == 53 and bird["DayId"] == day and bird["Age"] == day - 53 and
          bird["Adult"] == (day == 57) and not bird["Fed"] and not bird["Petted"] and
          bird["Produce"] is None and bird.get("LastProducedDayId") == (56 if day == 57 else None),
          "Chicken home, age, care or unit production")


def validate(case, world, days):
    entities = world["Entities"]
    if case in WELL:
        pending = case == "well-build"
        well, = entities["Buildings"]
        bags = {b["Id"]: b["Slots"] for b in entities["Inventories"]}
        check(world["Calendar"]["DayId"] == (51 if pending else 52) and
              world["Wallet"]["Gold"] == {"0": 7790} and world["Wallet"]["Version"] == 6 and
              len(world["Players"]) == 2 and not entities["Animals"] and
              all(p["ResumeLocationId"] == ("Cabin" if pending else "Farm") for p in world["Players"]) and
              well["Kind"] == 6 and well["RoomId"] is None and (well["Origin"]["X"], well["Origin"]["Y"]) == (60, 40) and
              (well["Level"] == 0 and well["Project"]["DaysLeft"] == 1 if pending
               else well["Level"] == 1 and well["Project"] is None) and
              all(sum(i["Quantity"] for i in bags[f"player:{n}"] if i and i["DefinitionId"] == "stone") == 5
                  for n in (1, 2)) and bags["player:2"][3]["Instance"]["Charge"] == 40,
              "Ordinary well day, cost, site, retained stone or water charge")
        if not pending:
            soil = entities["Soil"]
            check(len(soil) == 2 and all(t["IsWet"] for t in soil) and
                  {(t["Position"]["X"], t["Position"]["Y"]) for t in soil} == {(60, 18), (61, 18)},
                  "Expected two wet tiles by the field after the well opened")
        return
    if case in COOP:
        return validate_coop(case, world)
    if case in CRAFTS:
        return validate_crafts(case, world)
    if case in MINERALS:
        return validate_minerals(case, world)
    if case == "capital-confirm":
        return check_capital(world)
    ordinary = None if case in ("capital", "capital-start") else check_unpicked_materials(world)
    bags = {bag["Id"]: bag["Slots"] for bag in entities["Inventories"]}
    players = {p["Id"]: p for p in world["Players"]}
    if case in ("spring", "spring-resume"):
        check(world["Calendar"]["DayId"] == 1 and not world["Restoration"]["Slots"] and
              not world["TeamFlags"] and len(ordinary) == 11 and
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
    elif case in RACE:
        validate_race(world, case in ("race-refresh", "race-return"), ordinary, bags, players)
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
        check(sorted(node["CreatedDayId"] for node in ordinary) == [1] * 11 + [2] * 4,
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
              len(ordinary) == 11 and all(r["CreatedDayId"] == 1 for r in ordinary),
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
        units = {"spring-market": 1, "summer-funds": 7, "fall-funds": 7, "gold-funds": 2, "desert-funds": 5,
                 "rod-funds": 2, "ranch-funds": 2}.get(case, days)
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
                  sorted(r["CreatedDayId"] for r in ordinary) == [1] * 11 + [2] * 4,
                  "Ordinary first shipment and next-day replenishment")
        if case.endswith("-funds"):
            day, gold, version = {"summer-funds": (260, 1765, 15), "fall-funds": (281, 2075, 22),
                                  "gold-funds": (311, 929, 30), "desert-funds": (346, 1154, 32),
                                  "rod-funds": (4, 585, 2), "ranch-funds": (4, 585, 2)}[case]
            check(sold + 1 == day and world["Wallet"]["Gold"] == {"0": gold} and
                  world["Wallet"]["Version"] == version, f"{case} proceeds or sale date")
    elif case in RANCH:
        flow = world["ItemFlows"][-1]
        receipt = flow["Retail"]
        check(world["Calendar"]["DayId"] == 4 and 900 <= world["Calendar"]["TimeOfDay"] < 1600 and
              world["Wallet"]["Gold"] == {"0": 85} and world["Wallet"]["Version"] == 3 and
              all(p["ResumeLocationId"] == "AnimalShop" for p in players.values()) and
              flow["RuleReference"] == "shop:4:cc-178" and receipt["Shop"] == "AnimalShop" and
              receipt["PlayerId"] == 2 and receipt["UnitPrice"] == 50 and receipt["Quantity"] == 10 and
              receipt["WalletVersion"] == 3 and flow["Change"]["InventoryId"] == "player:2" and
              flow["Item"] == bags["player:2"][0] == dict(DefinitionId="cc-178", Quantity=10, Quality=0, Instance=None),
              "Wrong ranch receipt, position or inventory")
    elif case in CART:
        if case == "cart-funds":
            check(world["Calendar"]["DayId"] == 5 and world["Wallet"]["Gold"] == {"0": 780} and
                  world["LastSettlement"]["Economy"]["Revenue"] == 585 and len(world["ItemFlows"]) == 24,
                  "First market and three more spring shipments")
            return
        flow = world["ItemFlows"][-1]
        trade = flow["Retail"]
        if case == "cart-reset":
            check(world["Calendar"]["DayId"] == trade["Day"] + 1 and not world["Shop"]["Purchases"] and
                  flow["Item"] == bags["player:1"][0] and bags["player:2"][0] is None and
                  all(player["ResumeLocationId"] == "Cabin" for player in players.values()),
                  "Stale cart ledger or missing item")
            return
        check(trade["Shop"] == "Forest" and trade["Quantity"] == 1 and trade["PlayerId"] == 1 and
              trade["Day"] == world["Calendar"]["DayId"] and trade["Day"] % 7 in (0, 5) and
              world["Wallet"]["Gold"] == {"0": 780 - trade["UnitPrice"]} and
              flow["Item"] == bags["player:1"][0] and bags["player:2"][0] is None and
              all(player["ResumeLocationId"] == "Forest" for player in players.values()) and
              len(world["Shop"]["Purchases"]) == 1 and
              world["Shop"]["Purchases"][0]["GrantId"] == flow["OperationId"], "Stock, owner, cost or cart date")
    elif case in LAKE:
        check((world["Calendar"]["DayId"] == 29 if case in ("lake-summer", "lake-confirm") else
               10 <= world["Calendar"]["DayId"] <= 28) and world["Wallet"]["Gold"] ==
              {"0": 585 if case == "lake-funds" else 85}, f"{case} time or balance")
        if case == "lake-funds":
            check(world["LastSettlement"]["Economy"]["Revenue"] == 585, "Spring sale")
            return
        check(bags["player:1"][0]["DefinitionId"] == "fishing-rod" and
              sum(1 for f in world["ItemFlows"] if f.get("Retail")) == 1, "Bamboo pole or price")
        if case == "lake-shop":
            return
        species = [136, 142, 700, 698] if case in ("lake-summer", "lake-confirm") else [136, 142]
        catches = [f for f in world["ItemFlows"] if f["RuleReference"].startswith("fish:")]
        records = players[1]["Activity"]["Collections"]["Caught"]
        check([f["Item"]["DefinitionId"] for f in catches] == [f"cc-{i}" for i in species] and
              set(records) == {f"cc-{i}" for i in species} and
              all(record["Count"] == 1 and record["BestFishSize"] == 18 for record in records.values()) and
              "Caught" not in players[2]["Activity"]["Collections"] and
              all(p["ResumeLocationId"] == "Town" for p in players.values()) and
              players[1]["Skills"]["Fishing"]["Experience"] == len(species) * 5 and
              sorted(world["Restoration"]["Slots"]["7"]) == list(range(len(species))), f"{case} lake bundle")
        for slot, catch in enumerate(catches):
            paid, = (f for f in world["ItemFlows"] if f["RuleReference"] == f"offering:7:{slot}")
            check(paid["Item"] == catch["Item"] and paid["Change"] == dict(catch["Change"],
                  Before=paid["Item"], After=None), "Fish not debited from the catch slot")
    elif case in ROD:
        pole = bags["player:1"][0]
        caught = 2 if case in ("catch-stack", "stack-confirm") else int(case in ("rod-catch", "catch-confirm"))
        purchase = world["ItemFlows"][-1 - caught]
        if caught:
            flow = world["ItemFlows"][-1]
            fish = bags["player:1"][9]
            record = players[1]["Activity"]["Collections"]["Caught"]["cc-131"]
            check(fish and fish["DefinitionId"] == "cc-131" and fish["Quantity"] == caught and fish["Quality"] == 0
                  and flow["RuleReference"].startswith("fish:") and flow["Change"]["After"] == fish
                  and flow["Item"]["Quantity"] == 1 and flow["Change"]["InventoryId"] == "player:1"
                  and record["BestFishSize"] == (6 if caught == 1 else 8) and record["Count"] == caught
                  and "Caught" not in players[2]["Activity"]["Collections"]
                  and players[1]["Skills"]["Fishing"]["Experience"] == 5 * caught, "Sardine or fishing award")
        check(world["Wallet"]["Gold"] == {"0": 85} and world["Wallet"]["Version"] == 3 and
              world["Calendar"]["DayId"] == 4 and all(p["ResumeLocationId"] == "Beach" for p in players.values())
              and pole["DefinitionId"] == "fishing-rod" and pole["Instance"]["Durability"] == 100 and
              purchase["Change"]["After"] == pole and purchase["Retail"]["UnitPrice"] == 500 and
              purchase["Retail"]["Shop"] == "FishShop", "Bamboo pole, owner or price")
    elif case in CROPS:
        validate_garden(case, world)
    elif case in PANTRY:
        sow = case == "spring-sow"
        check(world["Wallet"]["Gold"] == {"0": 155} and world["Wallet"]["Version"] == 14 and
              world["Calendar"]["DayId"] == (236 if sow else 249), "Spring seed costs and crop date")
        plots = entities["Soil"]
        check(len(plots) == 2 and all(tile["Fertilizer"]["ItemId"] == "retaining-soil" and
              tile["IsWet"] for tile in plots), "retaining soil")
        check(len(players) == 2 and all(p["ResumeLocationId"] == ("Cabin" if sow else "Town")
              for p in players.values()), "grower locations")
        if sow:
            check({tile["Crop"]["CropId"] for tile in plots} == {"cc-190", "cc-192"}, "wrong seeds")
        else:
            check(all(tile["Crop"] is None for tile in plots) and
                  sorted(world["Restoration"]["Slots"]["0"]) == [0, 1, 2, 3], "spring offering")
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


def validate_race(world, refreshed, ordinary, bags, players):
    count = 2 if refreshed else 1
    awards = world["ItemFlows"][8:]  # Day one has four pickups and four shipments.
    expected = dict(DefinitionId="cc-20", Quality=1, Quantity=1, Instance=None)
    winners = {award["Change"]["InventoryId"] for award in awards}
    check(world["Calendar"]["DayId"] == 1 + count and len(awards) == len(winners) == count and
          winners <= {"player:1", "player:2"} and
          len(ordinary) == 14 and not any(resource["LocationId"] == "Mountain" and
              (resource["Position"]["X"], resource["Position"]["Y"]) == (14, 37) for resource in ordinary),
          "Unexpected pickup count, repeated owner or leftover leek")
    for award in awards:
        change = award["Change"]
        check(award["RuleReference"] == "forage:Mountain:14:37" and award["Kind"] == 0 and
              change["Slot"] == 0 and change["Before"] is None and change["After"] == award["Item"] == expected and
              bags[change["InventoryId"]][change["Slot"]] == expected, "Silver leek source, stack or slot")
    for i in (1, 2):
        owner = f"player:{i}"
        items = [item for item in bags[owner] if item and item["DefinitionId"] == "cc-20"]
        check(players[i]["ResumeLocationId"] == "Mountain" and
              players[i]["Skills"]["Foraging"]["Experience"] == 14 + 7 * (owner in winners) and
              items == ([expected] if owner in winners else []), "Wrong inventory or XP after contested pickup")


def validate_minerals(case, world):
    refreshed = case in ("mine-refresh", "mine-return")
    offered = case == "mine-offer"
    day = world["Calendar"]["DayId"]
    entities = world["Entities"]
    bags = {bag["Id"]: bag["Slots"] for bag in entities["Inventories"]}
    active = {(r["LocationId"], r["Position"]["X"], r["Position"]["Y"]): r["CreatedDayId"]
              for r in entities["Resources"] if r["LocationId"].startswith("UndergroundMine")}
    check(active == ({key: day for key in MINE_SITES} if refreshed else {}) and
          all(p["Mine"]["Deepest"] == 2 and p["ResumeLocationId"] == ("Town" if offered else "Mountain")
              for p in world["Players"]), "Mine resource reset, depth or rejoin point")
    if not refreshed:
        check(world["TeamFlags"]["mine.target.UndergroundMine1"]["Value"] == f"{day}/0" and
              len(entities["Drops"]) == 1 and entities["Drops"][0]["Item"]["DefinitionId"] == "ore",
              "Missing shared ladder or unexpected debris award")
    for (scene, x, y), (number, _, _) in MINE_SITES.items():
        item = dict(DefinitionId=f"cc-{number}", Quantity=1, Quality=0, Instance=None)
        who = "player:1" if number in (80, 84, 62) else "player:2"
        gain, = [f for f in world["ItemFlows"] if f["RuleReference"] == f"forage:{scene}:{x}:{y}"]
        check(gain["Item"] == item and gain["Change"]["InventoryId"] == who and
              all(bags[player].count(item) == int(player == who and not offered)
                  for player in ("player:1", "player:2")), "Missing or duplicated mineral " + str(number))
    if offered:
        slots = world["Restoration"]["Slots"]
        check(sorted(slots["21"]) == [0, 1, 2, 3] and 4 in slots["34"] and 3 in slots["32"],
              "Missing mineral credit")


def validate_crafts(case, world):
    state = world["Restoration"]
    slots = state["Slots"]
    bus = "23" in slots
    finished = case in ("finish-crafts", "crafts-confirm")
    expected = [0, 1] if case == "desert-harvest" else ([0, 1, 2, 8] if bus else [2, 8])
    if finished:
        expected.append(3)
    check(sorted(slots["19"]) == sorted(expected), f"{case} exotic credit")
    check(state["Readers"] == [1, 2] and state["RestoredRooms"] == ([1, 4] if finished else [4] if bus else []) and
          not state["Repairs"] and not state["BoatPassengers"] and not state["FerryReady"], f"{case} damaged restoration")
    if bus:
        day = 366 if finished else 346 if case == "desert-harvest" else 361
        check(world["Calendar"]["DayId"] == day and world["Wallet"]["Version"] == 34 and
              world["Wallet"]["Gold"] == {"0": 154} and
              set(world["TeamFlags"]) == {"travel.community-center", "travel.bus"}, "second pair of desert tickets")
    else:
        check(case in ("construction", "timber-confirm") and set(slots) == {"13", "17", "19"} and
              set(world["TeamFlags"]) == {"travel.community-center"}, "premature travel")
    check(len(world["Players"]) == 2 and all(p["ResumeLocationId"] == ("Cabin" if finished else "Town")
          for p in world["Players"]), "saved positions")
    if case != "desert-harvest":
        check(sorted(slots["17"]) == [0, 1, 2, 3], "construction credit")
        charges = [f for f in world["ItemFlows"] if f["RuleReference"].startswith("offering:17:")]
        check([(f["Item"]["DefinitionId"], f["Item"]["Quantity"]) for f in charges] ==
              [("wood", 99), ("wood", 99), ("stone", 99), ("cc-709", 10)] and
              [f["RuleReference"] for f in charges] == [f"offering:17:{i}" for i in range(4)] and
              all(f["Change"]["Before"] == f["Item"] and f["Change"]["After"] is None for f in charges),
              "two distinct 99 wood payments")
        for source, item, count, units in (("Farm:56:20", "wood", 15, 5), ("Backwoods:15:36", "wood", 15, 5),
                                           ("BusStop:13:23", "wood", 16, 3), ("Farm:57:20", "stone", 13, 3),
                                           ("Mountain:16:37", "stone", 11, 5), ("Woods:54:14", "cc-709", 5, 2)):
            found = [f for f in world["ItemFlows"] if f["RuleReference"] == f"forage:{source}"]
            check(len(found) == count and all(f["Item"] == dict(DefinitionId=item, Quantity=units, Quality=0,
                  Instance=None) for f in found), f"Construction source {source}")
    for slot in expected:
        number = {0: 88, 1: 90, 2: 78, 3: 420, 8: 257}[slot]
        (location, x, y), = [key for key, value in CRAFT_SITES.items() if value[0] == number]
        gained, spent = [f for f in world["ItemFlows"] if f["Item"]["DefinitionId"] == f"cc-{number}"]
        check(gained["RuleReference"] == f"forage:{location}:{x}:{y}" and
              spent["RuleReference"] == f"offering:19:{slot}" and spent["Item"] == gained["Item"] and
              spent["Change"] == dict(gained["Change"], Before=gained["Item"], After=None),
              f"Missing or duplicate exotic item {number}")


def check_capital(world):
    state = world["Restoration"]
    check(state["Readers"] == [1, 2] and state["RestoredRooms"] == [1, 4] and
          sorted(state["Slots"]["21"]) == [0, 1, 2, 3] and 4 in state["Slots"]["34"] and
          3 in state["Slots"]["32"] and not state["Repairs"] and not state["BoatPassengers"] and
          world["Wallet"]["Gold"]["0"] >= 100000 and not world["Shipping"]["Pending"] and
          all(p["ResumeLocationId"] == "Cabin" and p["Mine"]["Deepest"] == 2 for p in world["Players"]),
          "Lost rooms, mineral progress, depth or payment during ordinary shipments")


def extend(target, checkpoint, world, stage_pair, rejoin):
    """Repeatable milestones. Only the two managed clients can advance the host."""
    if checkpoint == "crafts-confirm":
        validate_crafts(checkpoint, world)
        mined = stage_pair("mine-start")
        rejoin("mine-confirm", mined)
        current = stage_pair("mine-offer")
        check(world["ItemFlows"] == mined["ItemFlows"][:-6] and mined["ItemFlows"] == current["ItemFlows"][:-6]
              and world["Wallet"] == mined["Wallet"] == current["Wallet"] and
              all(f["RuleReference"].startswith("offering:") for f in current["ItemFlows"][-6:]),
              "Exactly six collections and six offerings")
        checkpoint, world = "mine-offer", current
    if checkpoint == "mine-offer" or checkpoint.startswith("capital-") and checkpoint != "capital-confirm":
        while world["Wallet"]["Gold"]["0"] < 100000:
            calendar = world["Calendar"]
            days = 29 - calendar["Day"]
            case = "capital-start" if checkpoint == "mine-offer" else "capital"
            next_world = stage_pair(case, calendar["DayId"], days)
            revenue = next_world["LastSettlement"]["Economy"]["Revenue"]
            check(next_world["Calendar"]["DayId"] == calendar["DayId"] + days and
                  next_world["Wallet"]["Gold"]["0"] == world["Wallet"]["Gold"]["0"] + revenue and
                  next_world["Wallet"]["Version"] == world["Wallet"]["Version"] + 1 and
                  next_world["Restoration"] == world["Restoration"] and
                  next_world["ItemFlows"][:len(world["ItemFlows"])] == world["ItemFlows"] and
                  len(next_world["ItemFlows"]) - len(world["ItemFlows"]) ==
                  (days + 1) * len(FORAGE_IDS[calendar["Season"]]), "Unexpected income or material loss")
            world, checkpoint = next_world, case
        rejoin("capital-confirm", world)
        checkpoint = "capital-confirm"
    if checkpoint == "capital-confirm":
        check_capital(world)
        print(f"PASS ordinary mine donations and shared earnings {world['Wallet']['Gold']['0']}g", flush=True)
    if target == "capital":
        check(checkpoint == "capital-confirm", "Expected a finished Crafts Room or a verified shipment checkpoint")
        return
    import center_journey
    return center_journey.complete(target, checkpoint, world, stage_pair, rejoin)
