"""Verify the second half of the ordinary journey independently of the host."""


def check(ok, reason):
    if not ok:
        raise RuntimeError(reason)


# Required slots, not the number of alternatives shown in the menu.
ROOMS = ((0, 1, 2, 3, 4, 5), (13, 14, 15, 16, 17, 19), (6, 7, 8, 9, 10, 11),
         (20, 21, 22), (23, 24, 25, 26), (31, 32, 33, 34, 35))
VAULT = {23: 2500, 24: 5000, 25: 10000, 26: 25000}
REQUIRED = {bundle: 4 for room in ROOMS for bundle in room}
REQUIRED.update({3: 3, 4: 5, 5: 6, 9: 3, 11: 5, 14: 3, 19: 5, 20: 3, 22: 2, 31: 6, 34: 6, 35: 3})
REQUIRED.update({bundle: 1 for bundle in VAULT})
# These are the actual unit prices of the shipments in this route,
# including silver-quality stacks. All quality crops are kept for the Pantry.
PRICES = {16: 50, 18: 30, 20: 75, 22: 40, 396: 100, 398: 80, 402: 50,
          404: 40, 406: 100, 408: 90, 410: 20, 412: 70, 414: 187, 416: 100, 418: 60, 258: 50}
BOAT = {337: 5, 709: 200, 787: 5}


def count(world, number, player=1):
    return sum(item["Quantity"] for bag in world["Entities"]["Inventories"] if bag["Id"] == f"player:{player}"
               for item in bag["Slots"] if item and item["DefinitionId"] == f"cc-{number}" and not item["Quality"])


def verify_inventory(world):
    """Replay touched backpack slots. Only starter stock can predate the first transaction."""
    starters = {1: ("stone", 5), 5: ("turnip-seed", 10), 8: ("retaining-soil", 3)}
    actual = {i["Id"]: i["Slots"] for i in world["Entities"]["Inventories"] if i["Id"] in ("player:1", "player:2")}
    stacks = {}
    revision = 0
    for f in world["ItemFlows"]:
        c, item = f["Change"], f["Item"]
        key = (c["InventoryId"], c["Slot"])
        inventory, slot = key
        before, after = c["Before"], c["After"]
        check(revision < f["WorldRevision"] <= world["Revision"] and inventory in actual and
              0 <= slot < len(actual[inventory]) and f["Kind"] in (0, 1) and item["Quantity"] > 0,
              f"Invalid backpack history {key}")
        revision = f["WorldRevision"]
        if key not in stacks and before:
            check(starters.get(slot) == (before["DefinitionId"], before["Quantity"]) and
                  not before["Quality"] and before["Instance"] is None, f"Unknown starting stack {key}")
        else:
            check(stacks.get(key) == before, f"Discontinuous stack {key}")
        old = before["Quantity"] if before else 0
        new = old + (-1 if f["Kind"] else 1) * item["Quantity"]
        check((not before or before == dict(item, Quantity=old)) and new >= 0 and
              after == (dict(item, Quantity=new) if new else None), f"Bad grade or count {f['RuleReference']}")
        stacks[key] = after
    for (inventory, slot), value in stacks.items():
        check(actual[inventory][slot] == value, f"Saved inventory differs for {inventory} slot {slot}")


def verify_ledger(world, *, ferry=False):
    """Recompute the balance and match every standard offering to a real withdrawal."""
    verify_inventory(world)
    state = world["Restoration"]
    slots = {int(k): v for k, v in state["Slots"].items()}
    check(set(slots) <= REQUIRED.keys() and all(slots.get(i) == [0] for i in VAULT) and
          all(0 < len(v) <= REQUIRED[i] and len(v) == len(set(v)) for i, v in slots.items()), "Invalid bundle history")
    offered = set()
    receipts, shipments, operations = set(), set(), set()
    sales = spending = last_trade = 0
    parts = []
    for f in world["ItemFlows"]:
        check(f["OperationId"] not in operations, "Replayed operation")
        operations.add(f["OperationId"])
        source, *params = f["RuleReference"].split(":")
        item = f["Item"]
        amount = item["Quantity"]
        change = f["Change"]
        check(source in ("forage", "harvest", "shop", "plant", "fertilize", "offering", "shipping", "boat")
              and f["Kind"] == int(source not in ("forage", "harvest", "shop")), "Unexpected item source or sink")
        if source == "offering":
            bundle, slot = map(int, params)
            units = 5 if bundle == 3 else (99, 99, 99, 10)[slot] if bundle == 17 else (
                (10, 10, 3)[slot] if bundle == 35 else 1)
            rest = 2 if (bundle, slot) == (1, 2) else 0  # two surplus blueberries go to the bin
            check((bundle, slot) not in offered and bundle not in VAULT and amount == units and
                  (bundle != 3 or item["Quality"] == 2) and change["Before"] == dict(item, Quantity=amount + rest)
                  and change["After"] == (dict(item, Quantity=rest) if rest else None),
                  f"Bad debit for {bundle}/{slot}")
            offered.add((bundle, slot))
        elif source == "boat":
            number, = map(int, params)
            check(number in BOAT and item == dict(DefinitionId=f"cc-{number}", Quantity=BOAT[number], Quality=0,
                  Instance=None) and change["InventoryId"] == "player:1" and change["Before"] == item and
                  change["After"] is None, f"Invalid boat withdrawal {number}")
            parts.append(number)
        elif source == "shipping":
            number = int(item["DefinitionId"].removeprefix("cc-"))
            check(item["Quality"] == int(number in (20, 396, 406, 414)), "Lost shipment grade")
            sales += PRICES[number] * amount
            shipments.add(params[0])
        elif source == "shop":
            trade = f["Retail"]
            check(trade and trade["Id"] == f["OperationId"] and trade["Id"] not in receipts and
                  trade["Quantity"] == amount and last_trade < trade["WalletVersion"] <= world["Wallet"]["Version"] and
                  trade["UnitPrice"] > 0 and trade["Day"] == int(params[0]) and params[1] == item["DefinitionId"] and
                  change["InventoryId"] == f"player:{trade['PlayerId']}" and not item["Quality"], "Invalid retail receipt")
            last_trade = trade["WalletVersion"]
            receipts.add(trade["Id"])
            spending += trade["UnitPrice"] * amount
    check(parts in ([], [787, 709, 337]) and sorted(parts) == state["Repairs"] and
          state["BoatPassengers"] == ([1, 2] if ferry else []), "Wrong repair sequence or passenger history")
    check(offered == {(i, slot) for i, paid in slots.items() if i not in VAULT for slot in paid},
          "Offering ledger differs from credited slots")
    # Both passengers took two paid outbound buses. All return journeys are free.
    cost = sum(VAULT.values()) + 4 * 500 + (2 * 1000 if ferry else 0)
    check(world["Wallet"]["Gold"] == {"0": sales - spending - cost} and
          world["Wallet"]["Version"] == len(receipts) + len(shipments) + 8 + (2 if ferry else 0),
          f"Unexplained money change, sales {sales}, goods {spending}, repairs and fares {cost}")
    return sales, spending


def verify_center(world, *, ferry=False):
    state = world["Restoration"]
    sales, spent = verify_ledger(world, ferry=ferry)
    check(state["Readers"] == [1, 2] and state["RestoredRooms"] == list(range(6)) and
          {int(k): len(v) for k, v in state["Slots"].items()} == REQUIRED and
          sum(REQUIRED.values()) - len(VAULT) == 106, "Incomplete ordinary Community Center")
    return sales, spent


def delta(before, after):
    old = before["ItemFlows"]
    new = after["ItemFlows"]
    check(before["WorldId"] == after["WorldId"] and new[:len(old)] == old and
          before["Restoration"]["Readers"] == after["Restoration"]["Readers"] == [1, 2] and
          before["Restoration"]["ScrollDays"] == after["Restoration"]["ScrollDays"] and
          all(set(v).issubset(after["Restoration"]["Slots"][k]) for k, v in before["Restoration"]["Slots"].items()),
          "World, readers or paid ingredients changed")
    return new[len(old):]


def verify_fodder(before, after, case):
    flows = delta(before, after)
    if case == "grow-wheat":
        plots = {f"Farm:{x}:{y}" for x in range(58, 63) for y in (26, 28)}
        for batch, action, product in ((flows[:10], "plant", "seed-483"), (flows[10:20], "harvest", "cc-262")):
            check({f["RuleReference"] for f in batch} == {f"{action}:{p}" for p in plots} and
                  all(f["Item"]["DefinitionId"] == product and f["Item"]["Quantity"] == 1 for f in batch),
                  "Missing or duplicated wheat plot")
        check(len(flows) == 21 and flows[-1]["RuleReference"] == "offering:35:0" and
              after["Calendar"]["DayId"] == before["Calendar"]["DayId"] + 4 and not count(after, 262),
              "Ten wheat must cost four nights and one donation")
    else:
        wheat = case == "wheat-shop"
        product, shop, cost, buyer = ("seed-483", "SeedShop", 10, 1) if wheat else ("cc-178", "AnimalShop", 50, 2)
        trade = flows[0]["Retail"]
        check(len(flows) == (1 if wheat else 2) and trade["Shop"] == shop and trade["UnitPrice"] == cost and
              trade["PlayerId"] == buyer and trade["Quantity"] == 10 and flows[0]["Item"]["DefinitionId"] == product and
              (wheat or flows[-1]["RuleReference"] == "offering:35:1" and not count(after, 178, 2)),
              f"Unexpected {shop} order")
    verify_ledger(after)


def restored(world):
    slots = world["Restoration"]["Slots"]
    return [room for room, ids in enumerate(ROOMS)
            if all(len(slots.get(str(i), [])) == REQUIRED[i] for i in ids)]


def verify_markets(before, after, days, *, parts=False):
    start, end = (w["Calendar"]["DayId"] for w in (before, after))
    check(start < end <= start + days and not after["Shop"]["Purchases"] and
          all(p["ResumeLocationId"] == "Cabin" for p in after["Players"]) and
          after["Restoration"]["RestoredRooms"] == restored(after), "Market night or pending repair")
    orders, lumber = set(), 0
    purchases = {337: 0, 787: 0}
    for f in delta(before, after):
        source = f["RuleReference"]
        if source.startswith("shop:"):
            trade = f["Retail"]
            key = trade["Day"], f["Item"]["DefinitionId"]
            check(start <= key[0] < end and key[0] % 7 in (0, 5) and key not in orders and
                  trade["Shop"] == "Forest" and 1 <= trade["Quantity"] <= 5 and
                  (not parts or key[1] in ("cc-337", "cc-787")), f"Duplicate or invalid cart sale {key}")
            if parts:
                purchases[int(key[1].removeprefix("cc-"))] += trade["Quantity"]
                check(trade["PlayerId"] == 1, "Wrong buyer for boat part")
            orders.add(key)
        elif parts:
            check(source == "forage:Woods:54:14" and f["Item"]["DefinitionId"] == "cc-709" and
                  f["Item"]["Quantity"] == 2 and f["Change"]["InventoryId"] == "player:1", "Unknown hardwood source")
            lumber += 2
        else:
            check(source.startswith("offering:"), "Unexpected market operation " + source)
    check(after["Wallet"]["Version"] == before["Wallet"]["Version"] + len(orders) and
          lumber <= 2 * (end - start) and count(after, 709) == count(before, 709) + lumber,
          "Unexpected debit or extra pickup")
    if parts:
        check(before["Restoration"] == after["Restoration"] and
              lumber == min(2 * (end - start), 200 - count(before, 709)) and
              all(count(before, n) + q == count(after, n) <= BOAT[n] for n, q in purchases.items()),
              "Missing, extra or misplaced repair stack")
    verify_ledger(after)


def prepare_wheat(world, stage_pair):
    # Earning enough gold doesn't select a season. Finish the current
    # season normally until the Fall 1 to Fall 5 field and ranch trip fits.
    while (world["Calendar"]["Season"], world["Calendar"]["Day"]) != (2, 1):
        calendar = world["Calendar"]
        days = 29 - calendar["Day"]
        current = stage_pair("capital", calendar["DayId"], days=days)
        check(current["Calendar"]["DayId"] == calendar["DayId"] + days and
              current["Calendar"]["Season"] == (calendar["Season"] + 1) % 4 and current["Calendar"]["Day"] == 1 and
              current["Restoration"] == world["Restoration"] and
              current["Wallet"]["Gold"]["0"] == world["Wallet"]["Gold"]["0"] + current["LastSettlement"]["Economy"]["Revenue"] and
              all(f["RuleReference"].split(":")[0] in ("forage", "shipping") for f in delta(world, current)),
              "Expected an ordinary seasonal shipment before wheat")
        verify_ledger(current)
        world = current
    return world


def complete(target, checkpoint, world, stage_pair, rejoin):
    if checkpoint == "capital-confirm":
        world = prepare_wheat(world, stage_pair)
    if checkpoint in ("capital-confirm", "wheat-shop", "grow-wheat"):
        order = ("capital-confirm", "wheat-shop", "grow-wheat", "hay-shop")
        for phase in order[order.index(checkpoint) + 1:]:
            current = stage_pair(phase)
            verify_fodder(world, current, phase)
            checkpoint, world = phase, current
    if checkpoint == "hay-shop" or checkpoint.startswith("market-"):
        while len(restored(world)) < 6:
            if world["Calendar"]["DayId"] >= 112 * 40:
                missing = [i for i, n in REQUIRED.items() if len(world["Restoration"]["Slots"].get(str(i), [])) < n]
                raise RuntimeError(f"Forest 27,11 still waiting for bundles {missing} at day {world['Calendar']['DayId']}")
            current = stage_pair("market", world["Calendar"]["DayId"], days=56)
            verify_markets(world, current, 56)
            world = current
            print(f"MARKET day {world['Calendar']['DayId']} gold {world['Wallet']['Gold']['0']} "
                  f"rooms {restored(world)} slots {sum(map(len, world['Restoration']['Slots'].values()))}/110",
                  flush=True)
        rejoin("center-confirm", world)
        checkpoint = "center-confirm"
    if checkpoint == "center-confirm":
        sales, spent = verify_center(world)
        check(not world["Restoration"]["Repairs"] and not world["Restoration"]["FerryReady"] and
              all(not count(world, n, p) for n in BOAT for p in (1, 2)), "Early boat grant")
        print(f"PASS all six rooms restored, earned {sales}g, spent {spent}g on goods, invitation after restart", flush=True)
    if target == "center":
        check(checkpoint == "center-confirm", "Expected a verified Community Center checkpoint")
        return
    check(target == "island", "Unknown journey")
    island(checkpoint, world, stage_pair, rejoin)


def verify_dock(world, *, donated=False, open_for_travel=False, sailed=False):
    verify_center(world, ferry=sailed)
    state = world["Restoration"]
    check(state["Repairs"] == (sorted(BOAT) if donated else []) and state["FerryReady"] == open_for_travel and
          ("travel.ferry" in world["TeamFlags"]) == open_for_travel and
          all(count(world, n) == (0 if donated else amount) and count(world, n, 2) == 0
              for n, amount in BOAT.items()), "Repair gate or missing material")
    if open_for_travel:
        flag = world["TeamFlags"]["travel.ferry"]
        check(flag["Value"] == "open" and flag["Source"] == "boat-repair", "No overnight ferry unlock")
    if sailed:
        check(all(p["ResumeLocationId"] == "BoatTunnel" and p["ResumePosition"]["X"] == 6 and
                  p["ResumePosition"]["Y"] == 9.25 for p in world["Players"]), "Wrong return point")


def island(checkpoint, world, stage_pair, rejoin):
    collecting = checkpoint.startswith("parts-") and checkpoint != "parts-confirm"
    if checkpoint == "center-confirm" or collecting:
        # Maximum possible cost of five bars, five batteries and two fares.
        while not collecting and world["Wallet"]["Gold"]["0"] < 39500:
            calendar = world["Calendar"]
            days = 29 - calendar["Day"]
            current = stage_pair("capital", calendar["DayId"], days)
            check(current["Calendar"]["DayId"] == calendar["DayId"] + days and
                  current["Wallet"]["Gold"]["0"] > world["Wallet"]["Gold"]["0"] and
                  all(f["RuleReference"].split(":")[0] in ("forage", "shipping") for f in delta(world, current)),
                  "Extra island funding")
            verify_center(current)
            world = current
        first = world["Calendar"]["DayId"]
        while any(count(world, n) != amount for n, amount in BOAT.items()):
            day = world["Calendar"]["DayId"]
            have = {n: count(world, n) for n in BOAT}
            check(day - first < 112 * 40, f"Repair materials still incomplete on day {day}, Forest and Woods {have}")
            current = stage_pair("parts", day, days=28)
            verify_markets(world, current, 28, parts=True)
            world = current
            print(f"PARTS day {world['Calendar']['DayId']} gold {world['Wallet']['Gold']['0']} "
                  + " ".join(f"{n}×{count(world, n)}" for n in BOAT), flush=True)
        verify_dock(world)
        rejoin("parts-confirm", world)
        checkpoint = "parts-confirm"
    if checkpoint == "parts-confirm":
        verify_dock(world)
        current = stage_pair("dock-repair")
        check([f["RuleReference"] for f in delta(world, current)] == ["boat:787", "boat:709", "boat:337"] and
              world["Wallet"] == current["Wallet"] and
              all(p["ResumeLocationId"] == "BoatTunnel" for p in current["Players"]), "Wrong dock donations")
        world, checkpoint = current, "dock-repair"
    if checkpoint == "dock-repair":
        verify_dock(world, donated=True)
        current = stage_pair("ferry-open")
        check(not delta(world, current) and current["Calendar"]["DayId"] == world["Calendar"]["DayId"] + 1 and
              world["Wallet"] == current["Wallet"], "Ferry opening must cost one night and no gold")
        world, checkpoint = current, "ferry-open"
    if checkpoint == "ferry-open":
        verify_dock(world, donated=True, open_for_travel=True)
        current = stage_pair("embark")
        check(not delta(world, current) and world["Wallet"]["Gold"]["0"] - current["Wallet"]["Gold"]["0"] == 2000
              and current["Wallet"]["Version"] == world["Wallet"]["Version"] + 2, "Ferry charged wrong amount")
        world, checkpoint = current, "embark"
    if checkpoint == "embark":
        verify_dock(world, donated=True, open_for_travel=True, sailed=True)
        rejoin("ferry-confirm", world)
        checkpoint = "ferry-confirm"
    check(checkpoint == "ferry-confirm", "Expected an ordinary Community Center or island milestone")
    verify_dock(world, donated=True, open_for_travel=True, sailed=True)
    print(f"PASS paid first sailings, free returns and final restart, day {world['Calendar']['DayId']} "
          f"balance {world['Wallet']['Gold']['0']}g", flush=True)
