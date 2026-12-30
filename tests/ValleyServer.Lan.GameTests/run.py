#!/usr/bin/env python3
"""Optional local Netcode contract tests. Only --windowed starts interactive clients."""
import argparse
from contextlib import nullcontext, suppress
import hashlib
import ipaddress
import json
import os
from pathlib import Path
import re
import shutil
import signal
import socket
import subprocess
import tempfile
import time

import forage_journey
from farm_snapshot import check, read_snapshot

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
DEFAULT_GAME = Path.home() / "Library/Application Support/Steam/steamapps/common/Stardew Valley/Contents/MacOS"
P1_CASES = ("field", "cut-crops", "cut-full", "cut-rice", "cut-wheat", "cut-fiber", "cut-race", "cut-indoor",
            "cut-mixed", "cut-mixed-full", "orchard", "woodlot", "greenhouse", "ranch", "buy-animal", "pasture", "grass-starter", "grass-bag", "scythe", "workshop",
            "smelting", "preserves", "passive", "elevator", "combat", "sword", "pursuit", "mining")
LIVESTOCK_CASES = ("menu-chicken", "menu-duck", "menu-rabbit", "menu-cow", "menu-goat", "menu-sheep",
                   "menu-pig", "animal-separate", "animal-race")
MENU_CASES = ("well-menu", "carpenter-menu", "barn-menu", "carpenter-separate", "upgrade-coop", "upgrade-barn",
              "deluxe-coop", "deluxe-barn", *LIVESTOCK_CASES)
RANCH_EXTRA = ("barn-tools", "ranch-supplies", "layout", "breeding", "calf-name", "incubation", "incubator-input", "well-layout")
RANCH_CASES = ("ranch", "buy-animal", "pasture", "grass-starter", "grass-bag", "scythe", *RANCH_EXTRA)
RANCH_RESTARTS = ("ranch", *RANCH_EXTRA, "menu-chicken", "well-menu")
# These stages require the saved world from their base case. Only LAN
# callers select them directly. Local runs schedule them automatically.
RANCH_DAWN = "ranch-supplies-dawn"
HATCH_FOLLOWUPS = ("incubation-hatch", "incubation-rejoin")
LAN_FOLLOWUPS = tuple(case + "-resume" for case in RANCH_RESTARTS) + (RANCH_DAWN, *HATCH_FOLLOWUPS)
LAN_CASES = frozenset((*P1_CASES, *RANCH_CASES, *LAN_FOLLOWUPS, *MENU_CASES))
# Separate from generated P1 fixtures. Each step continues the same ordinary farm.
CARPENTER_STEPS = ("spring", "spring-resume", "spring-market", "ranch-funds", "income-0", "income-1", "coop-store")
COOP_STEPS = (*CARPENTER_STEPS, "coop-build", "coop-ready", "coop-stock", "coop-care", "coop-confirm")
WELL_STEPS = (*CARPENTER_STEPS, "well-build", "well-ready", "well-confirm")
LAN_ROUTES = {"p1": LAN_CASES, "coop": COOP_STEPS, "well": WELL_STEPS}
POWER = {"power-copper": (1, 3), "power-steel": (2, 5), "power-gold": (3, 9), "power-iridium": (4, 18)}
NETWORK_CASES = ("pair", "smith", "smith-menu", "smith-axes", "smith-separate", *POWER, "separate", "gift", "resident", "birthday", "tasks", "journal", "parcels", "mailbox", "mailbox-full", "four", "cabin", "craft", "barriers",
                 "rows", "forage", "storage", "legacy", "sign", *P1_CASES, *RANCH_EXTRA, *MENU_CASES, "rebase", "outdoors",
                 "spring", "woods", "dock-pair", "sail-pair")
LOCKED = {"locked-center": "Town", "locked-desert": "BusStop", "locked-island": "Beach"}
UNTICKETED = {"unticketed-desert": "BusStop", "unticketed-island": "Beach"}
DENIED = {**LOCKED, **UNTICKETED}
SOLO = ("boat-ferry", "boat-repair", "passenger-bus", "passenger-bus-separate", "vault-menu", "center-build", "center-scroll", "wizard-visit", "center-offer", "center-return", "mine-floor", "intro-probe", "intro-complete", "intro-return", *DENIED, "unavailable", "store", "store-resume", "retail", "retail-separate", "fish-counter", "smith-counter", "resident-gift", "resident-gift-resume", "town-tour", "coast", "inland", "center-resume", "demo")
CASES = ("mine-race", "mine-resume", "mine-duo", "cultivate", "rejoin", "chest", "drop", "overnight", "harvest", "forced", "mixed", "travel", "machines", "chat", *SOLO)


def stage(game, work, server, windowed, lan_only=False):
    check((game / "Stardew Valley.dll").is_file(), "Use --game to point to Contents/MacOS.")
    sdk = subprocess.check_output(["dotnet", "--list-sdks"], text=True)
    versions = re.findall(r"^(10\.\S+) \[(.*)\]$", sdk, re.MULTILINE)
    check(versions, ".NET SDK 10 required")
    version, directory = versions[-1]
    compiler = Path(directory) / version / "Roslyn/bincore/csc.dll"
    # The default process has no game loop, native window, sound or platform libraries.
    suffixes = ("*.dll", "*.dylib") if windowed else (
        "*.dll", "libSystem.*.dylib", "libhost*.dylib", "libclrjit.dylib", "libcoreclr.dylib")
    for suffix in suffixes:
        for file in game.glob(suffix):
            (work / file.name).symlink_to(file)
    (work / "Content").symlink_to(game.parent / "Resources/Content", target_is_directory=True)
    (work / "client.runtimeconfig.json").symlink_to(game / "Stardew Valley.runtimeconfig.json")
    # hostfxr looks for a companion manifest named after the test assembly.
    manifest = game / "Stardew Valley.deps.json"
    if not windowed and manifest.is_file():
        (work / "client.deps.json").symlink_to(manifest)
    clang = Path("/Library/Developer/CommandLineTools/usr/bin/clang")
    sysroot = Path("/Library/Developer/CommandLineTools/SDKs/MacOSX.sdk")
    flags = ["-isysroot", sysroot] if sysroot.exists() else []
    subprocess.run([clang if clang.exists() else "clang", *flags, "-arch", "x86_64", HERE / "runner.c",
                    "-o", "runner"], cwd=work, check=True)
    refs = [f"-r:{dll}" for dll in game.glob("System*.dll")]
    refs += [f"-r:{game / name}.dll" for name in ("Microsoft.CSharp", "Stardew Valley",
             "MonoGame.Framework", "StardewValley.GameData", "xTile", "mscorlib", "netstandard")]
    source = [HERE / "Client.cs", HERE / "Scenes.cs", HERE / "Client.Capacity.cs"] if windowed else [
        HERE / "Contracts.cs", HERE / "Pair.cs", HERE / "Pair.Farming.cs", HERE / "Pair.Ranch.cs", HERE / "Pair.Incubator.cs", HERE / "Pair.Smith.cs", HERE / "Pair.Tasks.cs", HERE / "Pair.Pasture.cs", HERE / "Pair.CoopJourney.cs", HERE / "Pair.BuildingMenu.cs", HERE / "Pair.AnimalMenu.cs", HERE / "Pair.Objects.cs",
        HERE / "Pair.ForageJourney.cs", HERE / "Pair.ForageRace.cs", HERE / "Pair.BusJourney.cs", HERE / "Pair.Pantry.cs",
        HERE / "Pair.SeasonalCrops.cs", HERE / "Pair.CraftMaterials.cs", HERE / "Pair.Angling.cs", HERE / "Pair.Cart.cs",
        HERE / "Pair.ShippingMenu.cs", HERE / "Pair.Minerals.cs", HERE / "Pair.Restoration.cs", HERE / "Pair.FerryJourney.cs"]
    source.append(HERE / "ExpectedCabin.cs")
    if not windowed:
        refs.append(f"-r:{game / 'Lidgren.Network.dll'}")
    subprocess.run(["dotnet", compiler, "-nologo", "-out:client.dll", *refs, *source],
                   cwd=work, check=True)
    if lan_only:
        return compiler, refs, source
    if windowed and server is None:
        subprocess.run(["dotnet", "build", ROOT / "src/ValleyServer.Lan", "-c", "Release",
                        "-o", work / "server"], cwd=ROOT, check=True)
    subprocess.run(["dotnet", "build", HERE / "Fixtures", "-c", "Release",
                    "-o", work / "fixtures"], cwd=ROOT, check=True)


def client_environment(work):
    home = work / "home"
    home.mkdir()
    return dict(HOME=str(home), XDG_CONFIG_HOME=str(home / ".config"), PATH="/usr/bin:/bin",
                SDL_VIDEODRIVER="disabled", SDL_AUDIODRIVER="dummy", ALSOFT_DRIVERS="null",
                DYLD_LIBRARY_PATH=str(work))


def network_client(work, log, env, port, options, timeout):
    # Loading the runtime and local data can dominate a low-priority test run.
    # Give startup its own deadline. Keep the per-message and scenario deadlines.
    start = time.monotonic()
    with log.open("w") as stream:
        client = subprocess.Popen(["./runner", "./libhostfxr.dylib", "./client.dll", str(port), *options],
                                  cwd=work, env=env, stdin=subprocess.DEVNULL, stdout=stream, stderr=subprocess.STDOUT)
    try:
        wait_for(client, log, "READY network client", 90)
        ready = time.monotonic()
        try:
            client.wait(timeout=timeout)
        except subprocess.TimeoutExpired as exc:
            raise RuntimeError(f"Network case timed out {timeout}s after startup. See {log}") from exc
    finally:
        stop(client, signal.SIGTERM)
    transcript = log.read_text(errors="replace")
    print(f"Client startup {ready - start:.2f}s, session {time.monotonic() - ready:.2f}s", flush=True)
    # A whole season can have tens of thousands of movement acknowledgements.
    # Keep all packets in pair.log but limit the successful batch summaries.
    if client.returncode == 0 and options and options[0] in (
            "income-start", "income", "capacity", "capacity-resume", "lan-coop", "lan-well"):
        summary = ("SHIPPED ", "PASS ", "ASSEMBLY ", "CHECK two claims", "CHECK slot", "CHECK 4/4", "CHECK 8/8",
                   "CARPENTER ", "CHECK well refill", "CHECK wet soil,")
        print("\n".join(line for line in transcript.splitlines() if line.startswith(summary)), flush=True)
    else:
        print(transcript, end="", flush=True)
    check(client.returncode == 0, f"Network client exited with code {client.returncode}. See {log}")
    return transcript


def lan_p1(work, output, env, endpoint, case, *, route="p1"):
    address, port = endpoint
    check(case in LAN_ROUTES.get(route, ()), "Expected one LAN test step")
    # Income batches span a season. Shop visits wait for the 09:00 opening.
    timeout = 90
    if case in ("income-0", "income-1"):
        timeout += 60 * (25 if case == "income-0" else 21)
    elif case in ("coop-store", "coop-ready"):
        timeout += 240
    options = [f"lan-{route}", case, str(address)]
    transcript = network_client(work, output / "pair.log", env, port, options, timeout)
    check(any(line.split()[:3] == ["PASS", "LAN", case] for line in transcript.splitlines()),
          f"{case} did not report its LAN result")
    return transcript


def lan_four(work, output, address):
    print(f"Four test players joining {address} on UDP 24642", flush=True)
    transcript = network_client(work, output / "lan-four.log", client_environment(work),
                                24642, ["lan-four", str(address)], 90)
    check("PASS LAN four " in transcript, "Four-player LAN session failed")


def contracts(work, output, network, server, selected=None, days=1, impaired=False):
    fixtures = ["dotnet", work / "fixtures/ValleyServer.Lan.GameTests.Fixtures.dll"]
    subprocess.run([*fixtures, "contracts", work / "data"], cwd=work, check=True)
    env = client_environment(work)
    result = subprocess.run(["./runner", "./libhostfxr.dylib", "./client.dll"], cwd=work, env=env,
                            stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=60)
    (output / "contracts.log").write_text(result.stdout)
    print(result.stdout, end="", flush=True)
    check(result.returncode == 0 and "PASS original Netcode" in result.stdout, "Local contracts failed")
    subprocess.run([*fixtures, "validate-contracts", work / "data"], cwd=work, check=True)
    if not network:
        return
    for case in NETWORK_CASES:
        if selected and case not in selected:
            continue
        folder = output if case == "pair" else output / case
        folder.mkdir(exist_ok=True)
        created = network_pair(work, folder, fixtures, server, env, case, days=days, impaired=impaired)
        if case not in ("pair", "smith", "smith-menu", "smith-axes", "craft", "resident", "birthday", "tasks", "journal", "parcels", "mailbox", "mailbox-full", "four", "sign", "outdoors", "spring", "woods", *RANCH_RESTARTS):
            continue
        resume = "resume" if case == "pair" else case + "-resume"
        saved = folder / "world"
        before = read_snapshot(saved) if case in ("four", "spring", "woods", "tasks", "journal", "parcels", "mailbox", "birthday", *RANCH_RESTARTS) else None
        (output / resume).mkdir()
        restored = network_pair(work, output / resume, fixtures, server, env, resume, saved, days, impaired=impaired)
        check(created == restored, f"Restart changed the {case} world")
        if before is not None:
            # Players reconnect in reverse order and leave without
            # taking any actions. Only the connection revisions should advance.
            after = read_snapshot(saved)
            check(after.pop("Revision") > before.pop("Revision"), f"{case} restart did not save")
            changed = sorted(key for key in before.keys() | after.keys()
                             if key not in before or key not in after or before[key] != after[key])
            check(not changed, f"{case} restart changed saved data: {changed}")
        if case == "incubation":
            for step in HATCH_FOLLOWUPS:
                (output / step).mkdir()
                result = network_pair(work, output / step, fixtures, server, env, step, saved, impaired=impaired)
                check(result == created, "Hatch used a different farm")
        if case == "ranch-supplies":
            morning = output / RANCH_DAWN
            morning.mkdir()
            refreshed = network_pair(work, morning, fixtures, server, env, morning.name, saved, impaired=impaired)
            check(refreshed == created, "Next-day stock used another farm")
        if case == "spring":
            market = output / "spring-market"
            market.mkdir()
            sold = network_pair(work, market, None, server, env, "spring-market", saved, impaired=impaired)
            check(sold == created, "The first shipment used another farm")


def network_pair(work, output, fixtures, executable, env, case="pair", world=None, days=1, impaired=False):
    if world is None:
        world = output / "world"
        if case not in ("four", "spring", "woods"):
            subprocess.run([*fixtures, case, world], cwd=work, check=True)
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as endpoint:
        endpoint.bind(("127.0.0.1", 0))
        port = str(endpoint.getsockname()[1])
    server_log = output / "server.log"
    command = [executable] if executable else ["dotnet", work / "fixtures/ValleyServer.Lan.dll"]
    if case == "four":
        command.extend(["--new-players", "4", "--bind", "127.0.0.1"])
    elif case in ("spring", "woods"):
        command.extend(["--new-players", "2"])
    # A published server must run without the SDK, the original game or client loader paths.
    server_env = dict(HOME=str(output), PATH="/usr/bin:/bin") if executable else None
    with server_log.open("w") as stream:
        server = subprocess.Popen([*command, "--data", world, "--port", port], cwd=output, env=server_env, stdout=stream,
                                  stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
    try:
        wait_for(server, server_log, "UDP 127.0.0.1:" + port, 15)
        options = [] if case == "pair" else [case]
        if case in ("four", "four-resume", "income", "income-start", "capital", "capital-start", "market", "parts"):
            options.append(str(days))
        timeout = 45 + (days * 6 if case == "four" else 0)
        if case in ("income", "income-start", "capital", "capital-start", "market", "parts"):
            timeout += 30 * days
        if case in ("summer", "fall", "winter") or case.endswith(("-harvest", "-shop", "-funds")):
            timeout += 28 * 6
        if case == "gold-shop":
            timeout += 180  # Winter nights, followed by the ordinary 09:00 opening.
        if case == "grow-wheat":
            timeout += 90
        if case == "cart-buy":
            timeout += 540
        if case in ("woods", "finish-crafts", "incubation-hatch"):
            timeout += 120
        if case == "construction":
            timeout += 900 if impaired else 300
        if case in ("dock-repair", "embark", "coop-store", "coop-ready", "smith-resume", "smith-menu-resume", "smith-axes-resume"):
            timeout += 180  # The shop opens at 09:00.
        if case in ("bus-trip", "desert-harvest"):
            timeout += 210  # Wait until 10:00 on an ordinary service day.
        if case == "spring-intro":
            timeout += 120  # The live clock takes 84 seconds to reach 08:00 from 06:00.
        link = nullcontext(port)
        if impaired:
            from impair import impaired_link
            link = impaired_link(port, output / "network.json")
        with link as client_port:
            transcript = network_client(work, output / "pair.log", env, client_port, options, timeout)
        check("PASS loopback " in transcript, f"{case} did not report its loopback result")
    finally:
        stop(server, signal.SIGTERM)
    check(server.returncode == 0 and "Shutdown saved revision" in server_log.read_text(), "Server shutdown failed")
    if case == "four":
        expected = list(range(2, days + 2))
        started = re.findall(r"^Overnight sync day (\d+) for 4 players$", server_log.read_text(), re.M)
        completed = re.findall(r"^Day (\d+) resumed for 4 players$", server_log.read_text(), re.M)
        received = re.findall(r"^MORNING (\d+)$", transcript, re.M)
        check(all(list(map(int, sequence)) == expected for sequence in (started, completed, received)),
              "Missing or duplicate night in the server or client transcript")
        retained = len(list(world.glob("snapshot-*.json")))
        check(min(days, 16) <= retained <= 16, f"Unexpected snapshot retention: {retained}")
    return validate_world(case, world, [], days=days)


def wait_for(process, log, marker, timeout):
    end = time.monotonic() + timeout
    while marker not in log.read_text(errors="replace"):
        if process.poll() is not None or time.monotonic() >= end:
            raise RuntimeError(f"Missing {marker} in {log}\n{log.read_text(errors='replace')[-1200:]}")
        time.sleep(0.1)


def stop(process, sig):
    if process.poll() is not None:
        return
    process.send_signal(sig)
    try:
        process.wait(timeout=15)
    except subprocess.TimeoutExpired:
        process.kill()
        process.wait()


def validate_world(case, save, logs, initial=None, *, days=1):
    world = read_snapshot(save)
    entities = world["Entities"]
    bags = {b["Id"]: b["Slots"] for b in entities["Inventories"]}
    players = {p["Id"]: p for p in world["Players"]}

    def count(name):
        return [sum(s["Quantity"] for s in bags[f"player:{n}"] if s and s["DefinitionId"] == name)
                for n in (1, 2)]

    def permanent_piles():
        # Untouched permanent piles keep their creation revision. Seasonal
        # sites are replaced at the boundary, even if nobody visited the map.
        season = world["Calendar"]["Season"]
        first = world["Calendar"]["DayId"] - world["Calendar"]["Day"] + 1
        required = forage_journey.FORAGE_IDS[season]
        sites = {(land["Id"], s["Tile"]["X"], s["Tile"]["Y"]): s for land in world["Locations"]
                 for s in land.get("ForageSites", []) if s.get("Season") is not None and land["Id"] not in ("Woods", "Railroad")}
        expected = {key for key, site in sites.items() if site["Season"] == season}
        check(len(sites) == 15 and len(expected) == len(required) and
              {sites[key]["Reward"]["DefinitionId"] for key in expected} == {f"cc-{n}" for n in required},
              "Seasonal site definitions")
        permanent = []
        for node in forage_journey.check_unpicked_materials(world):
            key = node["LocationId"], node["Position"]["X"], node["Position"]["Y"]
            if key not in sites:
                permanent.append(node)
                continue
            check(key in expected and node["CreatedDayId"] == first, "Stale or duplicated seasonal resource")
            expected.remove(key)
        check(not expected, "Missing seasonal resource")
        return permanent

    def morning(conditions):
        weather = conditions["Regions"]["Farm"]
        rain = weather["Today"]["Kind"] in ("Rain", "Storm")
        forecast = weather["Forecast"]["Kind"]
        forecast = "Sun" if forecast == "Sunny" else forecast
        expected = f'MORNING {conditions["Luck"]["DayId"]} {rain} {forecast} '
        for text in logs:
            matches = [line for line in text.splitlines() if line.startswith(expected)]
            check(len(matches) == 1 and float(matches[0].split()[-1]) == conditions["Luck"]["Value"],
                  f"Client morning differs from settlement, expected {expected}{conditions['Luck']['Value']}")

    if case in ("npc-day", "npc-resume"):
        check(world["Calendar"]["DayId"] == 2 and world["Conditions"]["Regions"]["Town"]["Today"]["Kind"] == "Sunny"
              and len(players) == 2 and all(p["ResumeLocationId"] == "SeedShop" for p in players.values()),
              "Both viewers should resume inside the shop on the second morning")
    elif case in ("cultivate", "rejoin"):
        soil = {(t["Position"]["X"], t["Position"]["Y"]): t for t in entities["Soil"] if t["LocationId"] == "Farm"}
        check(len(soil) == 2, "Expected two tilled tiles")
        for n, seed, fertilizer in ((1, "turnip-seed", "fertilizer"), (2, "bean-seed", "retaining-soil")):
            t = soil[59 + n, 18]
            check(t["IsWet"] and t["Crop"]["SeedId"] == seed and t["Crop"]["PlayerId"] == n
                  and t["Fertilizer"]["ItemId"] == fertilizer, "Saved crop")
            check(bags[f"player:{n}"][3]["Instance"]["Charge"] == 39
                  and players[n]["Vitals"]["Stamina"] == 266, "Tool costs")
        check(count("turnip-seed") == [9, 10] and count("bean-seed") == [3, 2]
              and count("fertilizer") == [4, 5] and count("retaining-soil") == [3, 2], "Planting costs")
    elif case == "chest":
        chest, = (c for c in entities["Chests"] if c["LocationId"] == "Farm")
        check(not any(bags[chest["InventoryId"]]) and chest["ColorRgb"] == 0x077bbe
              and count("wood") == [0, 20] and count("chest") == [1, 2], "Chest transfer")
    elif case == "overnight":
        morning(world["LastSettlement"]["ClosingConditions"])
        morning(world["Conditions"])
        check(world["Calendar"]["DayId"] == 3 and world["LastSettlement"]["DayId"] == 2
              and len(entities["Soil"]) == 2 and all(t["IsWet"] for t in entities["Soil"])
              and all(p["Vitals"]["Stamina"] == 268 for p in players.values()),
              "Two overnight settlements and post-sleep activity")
    elif case in ("forced", "mixed"):
        morning(world["Conditions"])
        check(world["Calendar"]["DayId"] == 2 and world["LastSettlement"]["DayId"] == 1
              and all(p["ResumeLocationId"] == "Cabin" and p["Passout"] is None
                      and p["Vitals"]["Stamina"] == 270 for p in players.values()), "Forced overnight recovery")
    elif case == "harvest":
        check(world["Calendar"]["DayId"] == 11 and world["LastSettlement"]["DayId"] == 10, "Ten nights")
        conditions_by_day = {}
        for file in save.glob("snapshot-*.json"):
            snapshot = json.loads(file.read_bytes())
            conditions_by_day[snapshot["Calendar"]["DayId"]] = snapshot["Conditions"]
        for day in range(2, 12):
            morning(conditions_by_day[day])
        soil = {t["Position"]["X"]: t["Crop"] for t in entities["Soil"] if t["LocationId"] == "Farm"}
        check(soil[60] is None and soil[61]["LastHarvestDayId"] == 11 and not soil[61]["IsMature"]
              and soil[61]["GrowthDays"] == 0, "Saved regrowth")
        harvests = [f for f in world["ItemFlows"] if f["RuleReference"].startswith("harvest:")]
        check(len(harvests) == 2 and count("turnip") == [1, 0] and count("bean") == [0, 1]
              and any(s and s["DefinitionId"] == "turnip" and s["Quality"] == 1 for s in bags["player:1"])
              and [players[n]["Skills"]["Farming"]["Experience"] for n in (1, 2)] == [8, 9],
              "Exactly two authorized harvests, silver quality, inventory and farming XP")
    elif case == "drop":
        check(not entities["Drops"] and count("wood") == [7, 13], "Pickup")
    elif case == "machines":
        jar, = entities["Objects"]
        check(jar["ReturnItem"]["DefinitionId"] == "preserver" and jar["Machine"]["Batch"] is None
              and len(entities["Soil"]) == 1 and not entities["Drops"] and count("sign") == [1, 1]
              and count("preserver") == [0, 1] and count("turnip") == [1, 0] and count("pickled-turnip") == [0, 1],
              "Object recovery and machine inventory")
        started, finished = world["ItemFlows"]
        check(started["OperationId"] == finished["ClosedOperationId"] and
              finished["Change"]["InventoryId"] == "player:2", "Paired production flows")
    elif case in ("sign", "sign-resume"):
        sign, = entities["Objects"]
        check(count("sign") == [0, 1] and count("wood") == [10, 10] and count("stone") == [5, 5] and
              count("chest") == [2, 2] and sign["Version"] == 3 and sign["ReturnItem"]["DefinitionId"] == "sign" and
              sign["Display"] == {"DefinitionId": "chest", "Quality": 0, "UpgradeLevel": 0} and
              not world["ItemFlows"], "Public icon changed private items or failed to persist")
    elif case in ("storage", "legacy"):
        chest, = entities["Chests"]
        contents = bags[chest["InventoryId"]]
        capacity = 8 if case == "legacy" else 36
        definition, = (item for item in entities["ItemDefinitions"] if item["Id"] == "chest")
        if case == "legacy":
            check(not entities["Resources"] and all("ForageSites" not in l for l in world["Locations"]),
                  "Unexpected supplies in a legacy world")
        check(len(contents) == definition["ChestCapacity"] == capacity and count("wood") == [8, 10] and count("stone") == [3, 5] and
              [(s["DefinitionId"], s["Quantity"]) for s in contents if s] ==
              [("tool", 1), ("stone", 2), ("wood", 7)] and not world["ItemFlows"], "Bulk storage conservation")
    elif case in ("woods", "woods-resume"):
        check(len(players) == 2 and world["Calendar"]["DayId"] == 2 and
              all(p["ResumeLocationId"] == "Woods" for p in players.values()) and
              count("cc-709") == [0, 4] and count("wood") == [13, 0] and count("stone") == [5, 13] and
              count("cc-257") == [1, 0] and count("cc-78") == [0, 1] and
              len(world["ItemFlows"]) == 9, "Mine, Woods or stack restoration")
    elif case in forage_journey.CASES:
        forage_journey.validate(case, world, days)
    elif case in ("outdoors", "outdoors-resume"):
        locations = {"BusStop", "Town", "Beach", "Mountain", "Railroad", "Backwoods", "Forest"}
        day = 2 if case == "outdoors-resume" else 1
        nodes = permanent_piles()
        check(len(nodes) == (4 if day == 1 else 11) and world["Calendar"]["DayId"] == day and
              all(n["CreatedDayId"] == (1 if n["LocationId"] == "Farm" else 2) for n in nodes) and
              {n["LocationId"] for n in nodes if n["LocationId"] != "Farm"} == (locations if day == 2 else set()),
              "Regional replenishment")
        check(all(p["ResumeLocationId"] == "Forest" and p["Skills"]["Foraging"]["Experience"] == 7
                  for p in players.values()) and count("wood") == [16, 15] and
              count("stone") == [8, 10] and count("turnip") == [0, 1] and count("bean") == [1, 0] and
              len(world["ItemFlows"]) == 7 and {f["RuleReference"].split(":")[1] for f in world["ItemFlows"]} == locations,
              "Regional forage conservation")
    elif case == "forage":
        check(count("wood") == [15, 10] and count("stone") == [5, 8] and count("turnip-seed") == [13, 10]
              and count("bean-seed") == [3, 4], "Forage inventory totals")
        nodes = permanent_piles()
        check(len(nodes) == 11 and all(node["CreatedDayId"] == (2 if node["LocationId"] == "Farm" else 1)
              for node in nodes)
              and len(world["ItemFlows"]) == 4 and all(f["RuleReference"].startswith("forage:Farm:")
              for f in world["ItemFlows"]), "Forage ledger and daily resources")
    elif case == "mining":
        check(world["TeamFlags"]["mine.rock.UndergroundMine4"]["Value"] == "1/3" and not entities["Drops"] and
              count("ore") == [25, 0] and count("cc-382") == [1, 0] and count("pickaxe") == [1, 0] and
              players[1]["Skills"]["Mining"]["Experience"] == 8, "pickaxe, copper or coal")
    elif case == "pursuit":
        check(players[1]["Vitals"]["Health"] == 1 and players[1]["ResumeLocationId"] == "Cabin"
              and players[2]["Vitals"]["Health"] == 100 and players[2]["ResumeLocationId"] == "UndergroundMine101"
              and world["Wallet"]["Gold"] == {"0": 90} and not entities["Drops"]
              and "mine.target.UndergroundMine101" not in world["TeamFlags"], "rescue, teammate or wallet")
    elif case == "sword":
        check(world["TeamFlags"]["mine.target.UndergroundMine101"]["Value"] == "1/0"
              and count("rusty-sword") == [1, 0] and len(entities["Drops"]) == 1
              and entities["Drops"][0]["Item"]["DefinitionId"] == "cc-767" and entities["Drops"][0]["Item"]["Quantity"] == 3
              and players[1]["Skills"]["Combat"]["Experience"] == 10
              and players[2]["Skills"]["Combat"]["Experience"] == 0, "wrong sword drop or credit")
    elif case == "combat":
        check(world["TeamFlags"]["mine.target.UndergroundMine101"]["Value"] == "1/0"
              and not entities["Drops"] and count("cc-767") == [3, 0]
              and players[2]["Skills"]["Combat"]["Experience"] == 10
              and players[1]["Skills"]["Combat"]["Experience"] == 0, "loot or combat XP assigned twice")
    elif case == "elevator":
        check(all(p["ResumeLocationId"] == "Mine" and p["Mine"]["ShaftDepth"] == 101
                  and p["Mine"]["Deepest"] <= 2 for p in players.values()) and not world["Dungeon"]["Bridge"],
              "elevator visit or generated dungeon leak")
    elif case == "passive":
        devices = entities["Objects"]
        check(len(devices) == 4 and all(x["Machine"]["Cycle"]["Progress"] == 0 for x in devices)
              and count("bee-house") == [0, 0] and count("lightning-rod") == [0, 0]
              and count("cc-340") == [1, 0] and count("cc-787") == [0, 1]
              and sum(1 for f in world["ItemFlows"] if f["RuleReference"].startswith("outdoor:")) == 2,
              "honey, charge, machine cycle or duplicate claim")
    elif case == "preserves":
        check(len(entities["Objects"]) == 2 and all(x["Machine"]["Batch"] is None for x in entities["Objects"])
              and count("wine-454") == [0, 1] and count("jelly-613") == [1, 0] and count("juice-Broccoli") == [1, 0]
              and sum(1 for f in world["ItemFlows"] if f["ClosedOperationId"]) == 2, "ingredient or ledger mismatch")
    elif case == "smelting":
        machine = entities["Objects"][0]
        check(machine["ReturnItem"]["DefinitionId"] == "furnace" and machine["Machine"]["Batch"] is None
              and count("cc-334") == [0, 1] and count("ore") == [0, 0] and count("cc-382") == [0, 0]
              and sum(1 for f in world["ItemFlows"] if f["RuleReference"].startswith("fuel:")) == 1,
              "furnace, bar or fuel ledger")
    elif case == "animal-race":
        check(len(entities["Animals"]) == 4 and {a.get("Name") for a in entities["Animals"]} == {None, "甲"}
              and {a["Stall"] for a in entities["Animals"]} == set(range(4)) and
              world["Wallet"]["Gold"] == {"0": 1900}, "contested stall overfilled or billed twice")
    elif case in (*LIVESTOCK_CASES, "menu-chicken-resume"):
        animal, = (a for a in entities["Animals"] if a.get("Name") == "春芽")
        home, = (h for h in entities["Buildings"] if h["Id"] == animal["HomeId"])
        chicken = case in ("menu-chicken", "menu-chicken-resume", "animal-separate")
        check(len(entities["Animals"]) == (2 if chicken else 1) and animal["OwnerId"] == 1 and
              animal["Stall"] == int(chicken) and animal["Age"] == 0 and home["Level"] >= 1 and
              world["Wallet"]["Gold"] == {"1" if case == "animal-separate" else "0": 1900},
              "native animal owner, name, stall, age or balance")
    elif case in ("well-layout", "well-layout-resume"):
        check(not entities["Buildings"] and count("wood") == [10, 10] and count("stone") == [5, 5] and
              all(bags[f"player:{n}"][3]["Instance"]["Charge"] == 0 for n in (1, 2)) and
              not any(world["Wallet"]["Gold"].values()),
              "well demolition, refund or stale water source")
    elif case in ("well-menu", "well-menu-resume"):
        well, = entities["Buildings"]
        check(world["Calendar"]["DayId"] == 6 and well["Kind"] == 6 and well["Level"] == 1 and
              well["Project"] is None and well["RoomId"] is None and not entities["Animals"] and
              (well["Origin"]["X"], well["Origin"]["Y"]) == (60, 40) and
              world["Wallet"]["Gold"] == {"0": 3100} and count("wood") == [10, 10] and count("stone") == [0, 5]
              and bags["player:2"][3]["Instance"]["Charge"] == 40 and
              len([f for f in world["ItemFlows"] if f["RuleReference"].startswith("build:")]) == 1,
              "well completion, construction cost, room or refill mismatch")
    elif case in MENU_CASES:
        house, = entities["Buildings"]
        level = 1 if case.startswith("upgrade-") else 2 if case.startswith("deluxe-") else 0
        cost = ((6000, 12000, 25000) if "barn" in case else (4000, 10000, 20000))[level]
        check(house["Level"] == level and house["Kind"] == (5 if "barn" in case else 4) and
              house["Project"]["DaysLeft"] == (2 if level else 3) and house["Project"]["Paid"] == cost and
              (house["Origin"]["X"], house["Origin"]["Y"]) == (60, 40) and
              world["Wallet"]["Gold"] == {"1" if case == "carpenter-separate" else "0": 3100} and
              count("wood") == [10, 10] and count("stone") == [0, 5],
              "native construction price, site or material mismatch")
    elif case == "buy-animal":
        check(len(entities["Animals"]) == 2 and {a["Stall"] for a in entities["Animals"]} == {0, 1}
              and world["Wallet"]["Gold"]["0"] == 1900, "ranch purchase, ID or gold")
    elif case == RANCH_DAWN:
        check(world["Calendar"]["DayId"] == 5 and world["Shop"]["DayId"] == 5 and
              not world["Shop"]["Purchases"] and count("milk-pail") == count("shears") == [0, 1] and
              count("cc-178") == [0, 5] and len(world["ItemFlows"]) == 9 and world["Wallet"]["Gold"] == {"0": 4850},
              "tool limits, inventory or wallet after overnight settlement")
    elif case in ("ranch-supplies", "ranch-supplies-resume"):
        purchases = [(p["PlayerId"], p["ItemId"], p["Quantity"]) for p in world["Shop"]["Purchases"]]
        check(purchases == [(1, "wood", 300), (1, "stone", 95), (2, "milk-pail", 1), (2, "shears", 1),
                            (2, "cc-178", 5)] and world["Wallet"]["Gold"] == {"0": 4850}
              and world["Wallet"]["Version"] == 6 and count("wood") == [310, 10] and count("stone") == [100, 5]
              and count("milk-pail") == count("shears") == [0, 1] and count("cc-178") == [0, 5]
              and all(p["ResumeLocationId"] == "AnimalShop" for p in players.values()),
              "carpenter or ranch counter, buyer, quantity, balance or extra purchase")
        flows = world["ItemFlows"]
        check(len(flows) == 9 and len({f["Retail"]["Id"] for f in flows}) == 5 and
              sum(f["Retail"]["UnitPrice"] * f["Item"]["Quantity"] for f in flows) == 7150,
              "purchase split, duplicate receipt or total")
    elif case in ("barn-tools", "barn-tools-resume"):
        expected = {"cc-186": 2, "cc-440": 1, "cc-436": 3}
        check(len(entities["Animals"]) == 3 and all(a["OwnerId"] == 2 and a["Produce"] is None
              for a in entities["Animals"]) and not world["Wallet"]["Gold"]
              and all(count(name) == [1, 0] for name in (*expected, "milk-pail", "shears"))
              and {s["DefinitionId"]: s["Quality"] for s in bags["player:1"]
                   if s and s["DefinitionId"] in expected} == expected
              and [players[i]["Skills"]["Farming"]["Experience"] for i in (1, 2)] == [30, 0]
              and sum(f["RuleReference"] == "animal:produce" for f in world["ItemFlows"]) == 3,
              "barn harvest, ownership, experience, quality, tools or ledger")
    elif case in ("cut-crops", "cut-full", "cut-rice", "cut-wheat", "cut-fiber", "cut-race", "cut-indoor",
                  "cut-mixed", "cut-mixed-full"):
        product = {"cut-rice": "cc-271", "cut-wheat": "cc-262", "cut-fiber": "fiber",
                   "cut-indoor": "fiber"}.get(case, "cc-250")
        full = case in ("cut-full", "cut-mixed-full")
        if case in ("cut-mixed", "cut-mixed-full"):
            patches = {g["Position"]["Y"]: g.get("GrassCuts", 0) for g in entities["Resources"]
                       if g["LocationId"] == "Farm" and g["Position"]["X"] == 59 and g["Position"]["Y"] in (17, 18)}
            check(patches == ({17: 3, 18: 0} if full else {18: 1}), "mixed grass and crop persistence")
        total = 0 if full else (8 if product == "fiber" else 2)
        check(count("scythe") == [1, int(case == "cut-race")] and count(product) == [total, 0]
              and not entities["Drops"] and count("cc-178") == [0, 0] and count("cc-770") == [0, 0]
              and len(entities["Soil"]) == 2 and all(bool(t.get("Crop")) == full for t in entities["Soil"])
              and sum(f["RuleReference"].startswith("harvest:") for f in world["ItemFlows"]) == (0 if full else 2),
              "non-atomic crop removal, incorrect harvest or extra drops")
    elif case == "scythe":
        check(count("scythe") == [1, 0] and count("fiber") == [0, 0]
              and not any(n["Kind"] == 0 for n in entities["Resources"])
              and sum(f["RuleReference"] == "farm:scythe" for f in world["ItemFlows"]) == 1,
              "grass removal, scythe ownership or unintended loot")
    elif case in ("grass-starter", "grass-bag"):
        grass = [n for n in entities["Resources"] if n["Kind"] == 0]
        check(len(grass) == 1 and grass[0]["LocationId"] == "Farm" and grass[0]["Position"]["X"] == 60
              and grass[0]["Position"]["Y"] == 21 and count("grass-starter") == [0, 0]
              and world["Wallet"]["Gold"]["0"] == 400
              and sum(f["RuleReference"] == "grass:plant" for f in world["ItemFlows"]) == 1,
              "starter quantity, tile, ledger or shared balance")
    elif case == "pasture":
        animal = entities["Animals"][0]
        check(len(entities["Animals"]) == 1 and animal["Fed"] and animal["Petted"]
              and animal.get("TroughSlot") is None and animal["Friendship"] == 5
              and animal["Produce"]["Item"]["DefinitionId"] == "cc-176"
              and not any(n["Kind"] == 0 for n in entities["Resources"])
              and count("cc-178") == [1, 0] and world["Calendar"]["TimeOfDay"] >= 1710
              and [players[i]["Skills"]["Farming"]["Experience"] for i in (1, 2)] == [5, 0],
              "outdoor grazing must preserve the egg and hay and award only one pet")
    elif case in ("incubation", "incubation-resume", "incubator-input", "incubator-input-resume"):
        house, = entities["Buildings"]
        job = house["Incubator"]
        cost, = world["ItemFlows"]
        check(job["OwnerId"] == 1 and job["ConsumptionId"] == cost["OperationId"] and job["Egg"] == cost["Item"]
              and cost["Change"]["InventoryId"] == "player:1" and cost["Item"]["Quantity"] == 1
              and cost["Item"]["DefinitionId"] == "cc-182" and cost["Item"]["Quality"] == 2
              and not entities["Animals"] and count("cc-182") == [1, 0] and count("cc-442") == [0, 1],
              "incubating egg payment or farm changed")
    elif case in HATCH_FOLLOWUPS:
        house, = entities["Buildings"]
        chick, = entities["Animals"]
        cost, = world["ItemFlows"]
        check(not house.get("Incubator") and chick["HomeId"] == house["Id"] and chick["OwnerId"] == 1
              and chick["HatchedFrom"] == cost["OperationId"] and chick["Name"] == "金羽"
              and chick["BornDayId"] == world["Calendar"]["DayId"] == 8 and chick["Stall"] == 0
              and count("cc-182") == [1, 0] and count("cc-442") == [0, 1], "hatch, charge or name changed")
    elif case in ("calf-name", "calf-name-resume"):
        parent, calf = sorted(entities["Animals"], key=lambda a: a["BornDayId"])
        check(calf["Name"] == "Blue 小牛" and calf["ParentId"] == parent["Id"] and parent["Name"] == "Daisy"
              and calf["OwnerId"] == 1 and calf["Version"] == 1 and not world["ItemFlows"],
              "name, parent, owner or replay changed across restart")
    elif case in ("breeding", "breeding-resume"):
        parent, baby = sorted(entities["Animals"], key=lambda a: a["BornDayId"])
        check(world["Calendar"]["DayId"] == 62 and parent["AllowReproduction"] and not parent["Fed"]
              and parent["Produce"]["Item"]["DefinitionId"] == "cc-184" and baby["BornDayId"] == 62
              and baby["ParentId"] == parent["Id"] and parent["HomeId"] == baby["HomeId"] and
              parent["OwnerId"] == baby["OwnerId"] == 1 and parent["Kind"] == baby["Kind"]
              and (parent["Stall"], baby["Stall"]) == (0, 1) and not baby.get("AllowReproduction") and
              not baby["Produce"] and not world["ItemFlows"], "parent link, stall, milk, toggle or birth count")
    elif case in ("layout", "layout-resume"):
        house, = entities["Buildings"]
        hen, = entities["Animals"]
        check((house["Origin"]["X"], house["Origin"]["Y"]) == (59, 40) and house["Version"] == 2 and
              (house["Entrance"]["X"], house["Entrance"]["Y"]) == (60, 43) and
              players[1]["ResumeLocationId"] == "Farm" and players[1]["ResumePosition"]["X"] == 60 and
              house["Id"] == hen["HomeId"] and hen["Produce"]["Item"]["DefinitionId"] == "cc-176" and
              {loc["Id"] for loc in world["Locations"] if loc["Id"].startswith("room-")} ==
              {"room-00000000000000000000000000000171"} and not world["ItemFlows"],
              "relocation lost the hen or egg, generated a refund or kept an empty barn")
    elif case in ("ranch", "ranch-resume"):
        check(len(entities["Buildings"]) == 2 and players[1]["ResumeLocationId"] == "Farm"
              and players[1]["ResumePosition"]["Y"] == 43.25 and sorted(count("cc-176")) == [0, 1]
              and [players[i]["Skills"]["Farming"]["Experience"] for i in (1, 2)]
              == [5 + count("cc-176")[0] * 10, count("cc-176")[1] * 10]
              and sum(f["RuleReference"] == "animal:produce" for f in world["ItemFlows"]) == 1
              and count("cc-178") == [0, 0] and entities["Animals"][0]["Fed"] and entities["Animals"][0]["Petted"]
              and entities["Animals"][0]["Produce"] is None and entities["Animals"][0]["TroughSlot"] == 0
              and entities["Animals"][0]["Friendship"] == 5 and any(h["AnimalDoorOpen"] and h["Version"] == 3 for h in entities["Buildings"]),
              "ranch construction, animal door, care, egg or warp")
    elif case == "greenhouse":
        check(len(entities["Soil"]) == 1 and entities["Soil"][0]["LocationId"] == "Greenhouse"
              and entities["Soil"][0]["Crop"]["SeedId"] == "seed-802" and count("seed-802") == [0, 0],
              "greenhouse root or cactus debit")
    elif case == "woodlot":
        pine, oak = sorted(entities["Trees"], key=lambda t: t["Position"]["X"])
        check(pine["SeedId"] == "wild-311" and pine["Tap"]["LastHarvest"] is None
              and pine["Tap"]["Started"] == world["Calendar"]["DayId"]
              and oak["SeedId"] == "wild-309" and oak["Stage"] == 0 and count("cc-726") == [1, 0]
              and count("tapper") == count("wild-309") == [0, 0], "pine tar credit or oak seed debit")
    elif case == "orchard":
        trees = sorted(entities["Trees"], key=lambda t: t["Position"]["X"])
        check(len(trees) == 2 and trees[0]["Fruit"] == 0 and trees[0]["LastShakenDayId"] == 59
              and trees[1]["Stage"] == 0 and count("cc-613") == [3, 0] and count("sapling-633") == [0, 0]
              and not entities["Drops"], "orchard ledger, duplicate debris or seed cost")
    elif case == "field":
        soil = entities["Soil"]
        check(world["Calendar"]["DayId"] == 5 and len(soil) == 3 and
              all(t["Crop"] is None and t["IsWet"] and t["Fertilizer"]["ItemId"] == "retaining-soil" for t in soil)
              and count("retaining-soil") == [0, 3] and count("turnip-seed") == [10, 7] and count("turnip") == [3, 0]
              and players[1]["Skills"]["Farming"]["Experience"] == 24, "Grouped field and backpack accounting")
        flows = world["ItemFlows"]
        check(len(flows) == 9 and len({f["OperationId"] for f in flows}) == 9 and
              [f["RuleReference"].split(":")[0] for f in flows] == ["fertilize"] * 3 + ["plant"] * 3 + ["harvest"] * 3,
              "Expected three soil debits, three seed debits and three harvest credits")
    elif case == "rebase":
        soil = entities["Soil"]
        check(not entities["Drops"] and count("wood") == [10, 10] and len(soil) == 2 and
              {(t["Position"]["X"], t["Position"]["Y"]) for t in soil} == {(60, 18), (59, 18)}
              and players[1]["Vitals"]["Stamina"] == 266 and bags["player:1"][2]["Instance"]["Durability"] == 100,
              "Stale edit after replacing the farm")
    elif case == "rows":
        check(count("wood") == [10, 10] and len(entities["Soil"]) == 1 and entities["Soil"][0]["IsWet"] and
              (entities["Soil"][0]["Position"]["X"], entities["Soil"][0]["Position"]["Y"]) == (60, 16) and
              [players[n]["Vitals"]["Stamina"] for n in (1, 2)] == [260, 264] and
              bags["player:2"][3]["Instance"]["Charge"] == 37 and
              bags["player:1"][2]["Instance"]["Durability"] == 100 and
              bags["player:2"][3]["Instance"]["Durability"] == 100, "Grouped tool accounting")
    elif case == "barriers":
        barriers = entities["Objects"]
        check(world["Calendar"]["DayId"] == 2 and len(barriers) == 2 and count("wood") == [8, 0] and
              {(o["ReturnItem"]["DefinitionId"], o["Fixture"]["Kind"]) for o in barriers} ==
              {("fence", 1), ("gate", 2)} and
              all(o["Fixture"]["Durability"] == 6 and not o["Fixture"]["Open"] for o in barriers),
              "Barrier ownership, state or wear")
    elif case in ("craft", "craft-resume"):
        check(count("wood") == [0, 10] and count("chest") == [3, 2] and count("sign") == [2, 1] and
              count("gate") == [1, 0] and count("fence") == [5, 0] and not entities["Drops"], "Crafted stock")
        flows = world["ItemFlows"]
        check(len(flows) == 10 and len({f["WorldRevision"] for f in flows}) == 5 and
              all(f["Change"]["InventoryId"] == "player:1" for f in flows), "Crafting transactions")
        activity = players[1]["Activity"]
        check(activity["Stats"]["ItemsCrafted"]["Value"] == 8 and
              activity["Collections"]["Crafted"]["fence"]["Count"] == 5, "Crafted collection")
    elif case == "workshop":
        jar, = entities["Objects"]
        start, finish = world["ItemFlows"]
        check(jar["LocationId"] == "Cabin" and jar["Machine"]["Batch"] is None and
              not entities["Soil"] and not entities["Drops"] and count("sign") == [1, 1] and
              count("preserver") == [0, 1] and count("turnip") == [1, 0] and
              count("pickled-turnip") == [0, 1] and start["OperationId"] == finish["ClosedOperationId"],
              "Indoor production")
    elif case == "cabin":
        check(count("stone") == [3, 7] and not entities["Drops"], "Cabin discard and pickup")
        chest, = entities["Chests"]
        contents = bags[chest["InventoryId"]]
        check(count("wood") == [7, 13] and chest["LocationId"] == "Cabin" and
              chest["ColorRgb"] == 0x0771C3 and contents[0]["Quantity"] == 5 and
              contents[1]["DefinitionId"] == "tool", "Cabin chest storage")
    elif case in ("four", "four-resume"):
        check(len(players) == 4 and len({(p["BedPosition"]["X"], p["BedPosition"]["Y"]) for p in players.values()}) == 4,
              "Four-player bed allocation")
        calendar = world["Calendar"]
        check(calendar["DayId"] == days + 1 and world["LastSettlement"]["DayId"] == days and
              (calendar["Year"], calendar["Season"], calendar["Day"], calendar["TimeOfDay"]) ==
              (1 + days // 112, days // 28 % 4, 1 + days % 28, 600) and
              all(p["ResumeLocationId"] == "Cabin" and bags[f"player:{n}"][0]["Quantity"] == 10
                  for n, p in players.items()), "Four-player settlement")
        nodes = permanent_piles()
        check(len(nodes) == 11 and all(n["CreatedDayId"] == 1 for n in nodes),
              "Untouched forage was duplicated or replaced")
    elif case in POWER:
        grade, length = POWER[case]
        tool = bags["player:1"][2]["Instance"]
        can = bags["player:2"][3]["Instance"]
        check(tool["UpgradeLevel"] == can["UpgradeLevel"] == grade and
              can["Charge"] == 40 + 15 * grade - (grade + 1) and not entities["Drops"] and
              players[1]["Vitals"]["Stamina"] == 270 - 2 * grade and
              players[2]["Vitals"]["Stamina"] == 270 - 2 * (grade + 1) and
              len(entities["Soil"]) == length and all(t["IsWet"] for t in entities["Soil"]),
              "charged tool area, level, water or drops")
    elif case in ("smith", "smith-resume", "smith-menu", "smith-menu-resume", "smith-separate", "smith-axes", "smith-axes-resume"):
        pending = not case.endswith("-resume")
        check(world["Calendar"]["DayId"] == (1 if pending else 3) and
              not any(world["Wallet"]["Gold"].values()) and count("cc-334") == [0, 0],
              "smith date, money or bars")
        paid = [f for f in world["ItemFlows"] if f["RuleReference"].startswith("smith:")]
        check(len(paid) == 4 and sum(f["Item"]["Quantity"] for f in paid) == 10, "smith payment records")
        expected = ("axe", "pickaxe") if case.startswith("smith-axes") else ("watering-can", "tool")
        for n, tool in enumerate(expected, 1):
            order = players[n].get("Upgrade")
            kept = [s for s in bags[f"player:{n}"] if s and s["DefinitionId"] == tool]
            if pending:
                check(not kept and order["AtBlacksmith"] and not order["Ready"] and
                      order["Tool"]["DefinitionId"] == tool and order["TargetLevel"] == 1,
                      "tool not in escrow")
            else:
                check(not order and len(kept) == 1 and kept[0]["Instance"]["UpgradeLevel"] == 1,
                      "missing or repeated collection")
    elif case in ("mailbox-full", "mailbox-full-resume"):
        retried = case.endswith("-resume")
        letter, = players[2]["Mail"]
        check(world["Calendar"]["DayId"] == 2 and bool(letter.get("Receipt")) == retried
              and letter["Parcel"]["Sender"] == 1 and count("wood") == [7, 99]
              and len(world["ItemFlows"]) == (3 if retried else 1)
              and len(players[1]["Mail"]) == int(retried), "delayed parcel was lost, given early or duplicated")
    elif case in ("parcels", "parcels-resume", "mailbox", "mailbox-resume"):
        mail = players[2]["Mail"]
        check(world["Calendar"]["DayId"] == 2 and len(mail) == 1 and not players[1]["Mail"]
              and mail[0]["Parcel"]["Sender"] == 1 and mail[0]["Receipt"]["PlayerId"] == 2
              and count("wood") == [7, 13] and len(world["ItemFlows"]) == 2,
              "parcel timing, payee, source or duplicated item")
    elif case in ("journal", "journal-resume"):
        check(len(players[1]["Quests"]) == 4 and not players[2]["Quests"] and len(world["Orders"]) == 4
              and not world["ItemFlows"] and all(not q.get("Reward") for q in players[1]["Quests"] + world["Orders"]),
              "journal visibility, task count or unearned reward")
    elif case in ("tasks", "tasks-resume"):
        check(count("wood") == [7, 4] and count("berry") == [1, 0] and count("ore") == [0, 2]
              and len(players[1]["Quests"]) == 2 and not players[2]["Quests"] and len(world["Orders"]) == 1
              and players[1]["Quests"][0]["Reward"]["PlayerId"] == 1 and world["Orders"][0]["Reward"]["PlayerId"] == 2
              and sum(f["RuleReference"].startswith("quest:") for f in world["ItemFlows"]) == 4,
              "task history, ownership, quest costs or prize count")
    elif case in ("birthday", "birthday-resume"):
        bond, = world["Bonds"]
        flow, = world["ItemFlows"]
        key = "dialogue." + bond["Other"]["NpcId"].replace("-", "")
        check(bond["PlayerId"] == 1 and bond["Points"] == 56 and bond["WeeklyGifts"] == 2 and
              bond["LastGiftDay"] == 26 and count("turnip") == [9, 0] and flow["Item"]["Quality"] == 2 and
              flow["Item"]["Quantity"] == 1 and flow["RuleReference"] == "gift:" + key.split(".")[1] and
              players[1]["PersonalFlags"][key]["Value"] == "26/Greeting" and key not in players[2]["PersonalFlags"],
              "Birthday bonus, held quality, payment or gift limit")
    elif case in ("resident", "resident-resume", "resident-gift", "resident-gift-resume"):
        bond, = world["Bonds"]
        key = "dialogue." + bond["Other"]["NpcId"].replace("-", "")
        check(bond["PlayerId"] == 1 and bond["Points"] == 12 and bond["WeeklyGifts"] == 1 and
              bond["LastGiftDay"] == 1 and count("wood") == [9, 10] and
              players[1]["PersonalFlags"][key]["Value"] == "1/Greeting" and key not in players[2]["PersonalFlags"],
              "Resident friendship history is per role")
        if case.startswith("resident-gift"):
            flow, = world["ItemFlows"]
            check(initial and world["WorldId"] == initial["WorldId"] and world["Calendar"]["DayId"] == 1 and
                  players[1]["ResumeLocationId"] == "SeedShop" and
                  all(world[k] == initial[k] for k in ("Wallet", "Shop", "TeamFlags")),
                  "Same farm, day and store without purchases")
            check(flow["RuleReference"] == "gift:" + key.split(".")[1] and
                  flow["Change"]["InventoryId"] == "player:1" and flow["Change"]["Slot"] == 0 and
                  flow["Item"]["DefinitionId"] == "wood" and flow["Item"]["Quantity"] == 1,
                  "One held gift reached the correct resident")
            if case == "resident-gift-resume":
                check(initial["Bonds"] == world["Bonds"] and initial["ItemFlows"] == world["ItemFlows"],
                      "Same-day repeat changed a saved bond or charged the player twice")
    elif case == "gift":
        check(count("wood") == [9, 11] and not entities["Drops"], "Gift conservation")
        bond, = world["Bonds"]
        check(bond["Points"] == 10 and bond["WeeklyGifts"] == 1 and bond["LastGiftDay"] == 1,
              "Wrong relationship after gift")
    elif case == "separate":
        check(count("wood") == [8, 10] and count("stone") == [5, 1], "Personal inventory conservation")
        check(not world["Shipping"]["Pending"] and world["Wallet"]["Gold"] == {"1": 4, "2": 12},
              "Personal payouts")
        check(world["Calendar"]["DayId"] == 2 and len(world["LastSettlement"]["Economy"]["Shipments"]) == 2,
              "Personal overnight settlement")
    elif case in ("pair", "resume"):
        check(count("turnip") == [1, 0] and sum(f["RuleReference"] == "food:turnip" for f in world["ItemFlows"]) == 1,
              "Meal not committed exactly once")
        check(count("wood") == [7, 10] and bags["player:2"][3]["Instance"]["Charge"] == 39, "Paired items")
        check(len(entities["Soil"]) == 1 and not entities["Soil"][0]["IsWet"] and world["Calendar"]["DayId"] == 2
              and all(p["Vitals"]["Stamina"] == 270 for p in players.values()), "Paired morning")
        check(not entities["Drops"] and not world["Shipping"]["Pending"] and world["Wallet"]["Gold"] == {"0": 6}, "Paired payout")
        entry, = world["LastSettlement"]["Economy"]["Shipments"]
        check(entry["PlayerId"] == 1 and entry["Item"]["Quantity"] == 3 and entry["UnitPrice"] == 2
              and entry["Item"]["DefinitionId"] == "wood", "Paired bin")
    elif case == "chat":
        serialized = json.dumps(world, ensure_ascii=False)
        check(all(text not in serialized for text in ("orchard-team", "orchard-whisper")),
              "Chat should never enter saved player data")
    elif case in ("intro-complete", "intro-return"):
        check(world["TeamFlags"].get("travel.community-center", {}).get("Value") == "open"
              and "travel.practice" not in world["TeamFlags"] and players[1]["ResumeLocationId"] == "Town",
              "Confirmed community center event did not persist")
    elif case == "intro-probe":
        observation = re.search(r"^RESULT observedTown=True observedEvent=(True|False) frames=(\d+)$", logs[0], re.MULTILINE)
        check(observation and int(observation[2]) >= 600, "No complete town observation")
        print(f"OBSERVATION day 5 town entry, any event observed={observation[1]}. Story progression is not asserted.", flush=True)
        check(world["Calendar"]["Day"] == 5 and world["Calendar"]["Year"] == 1 and
              world["Calendar"]["Season"] == 0 and world["Calendar"]["TimeOfDay"] >= 1000 and
              all(r["Today"]["Kind"] == "Sunny" for r in world["Conditions"]["Regions"].values()) and
              players[1]["ResumeLocationId"] == "Town", "Day 5 town entry")
    elif case in DENIED:
        check(initial and world["WorldId"] == initial["WorldId"] and players[1]["ResumeLocationId"] == DENIED[case],
              "Denied travel must stay on the same farm and map")
        expected = {} if case in LOCKED else {"travel.bus" if case == "unticketed-desert" else "travel.ferry": "open"}
        check({k: v["Value"] for k, v in world["TeamFlags"].items()} == expected, "Unexpected travel access")
        check(all(world[key] == initial[key] for key in ("TeamFlags", "Wallet", "Shop", "ItemFlows"))
              and world["Wallet"]["Gold"] == {"0": 5000}, "Travel changed access, wallet, shop or item history")
        check(bags == {b["Id"]: b["Slots"] for b in initial["Entities"]["Inventories"]},
              "Travel changed a backpack or chest slot")
        match = re.search(r"^POSITION ([0-9.]+) ([0-9.]+)$", logs[0], re.MULTILINE)
        check(match, "Missing final player coordinates")
        x, y = map(float, match.groups())
        pos = players[1]["ResumePosition"]
        # The client prints floats and the save stores the same positions as doubles.
        check(abs(pos["X"] - x) < 0.00001 and abs(pos["Y"] - y) < 0.00001,
              "Movement after refusal must reach the server")
    elif case in ("town-tour", "coast", "inland", "center-resume"):
        check(players[1]["ResumeLocationId"] == "Town", "Return to Town")
    elif case == "demo":
        check(len(players) == 4 and world["Calendar"]["DayId"] == 2 and
              count("turnip-seed") == [11, 10] and len(world["Shop"]["Purchases"]) == 1 and
              world["Wallet"]["Gold"] == {"1": 80, "2": 100, "3": 100, "4": 100}, "Demo purchase and separate purses")
    elif case in ("fish-counter", "smith-counter"):
        name, shop, price = ("bait", "FishShop", 5) if case == "fish-counter" else ("ore", "Blacksmith", 75)
        entry, = world["Shop"]["Purchases"]
        trade, = world["ItemFlows"]
        check(world["Wallet"]["Gold"] == {"0": 500 - price} and count(name) == [1, 0] and
              entry["ItemId"] == name and entry["Quantity"] == 1 and trade["Retail"]["Shop"] == shop and
              trade["Retail"]["UnitPrice"] == price, "Vendor settlement")
    elif case in ("retail", "retail-separate"):
        purchase, sale = world["ItemFlows"]
        entry, = world["Shop"]["Purchases"]
        check(world["Wallet"]["Gold"] == {"0" if case == "retail" else "1": 550} and count("turnip-seed") == [11, 10] and
              not bags["player:1"][9] and entry["ItemId"] == "turnip-seed" and entry["Quantity"] == 1,
              "One purchase and a sale of two parsnips")
        for flow, item, quantity, price in ((purchase, "turnip-seed", 1, 20), (sale, "turnip", 2, 35)):
            receipt = flow["Retail"]
            check(receipt["Shop"] == "SeedShop" and receipt["PlayerId"] == 1 and
                  receipt["UnitPrice"] == price and receipt["Quantity"] == quantity and
                  flow["Item"]["DefinitionId"] == item and flow["Item"]["Quantity"] == quantity and
                  flow["Change"]["InventoryId"] == "player:1", "Unexpected shop receipt")
        check(sale["RuleReference"] == "shop:sale" and sale["Retail"]["WalletVersion"] ==
              purchase["Retail"]["WalletVersion"] + 1 == world["Wallet"]["Version"], "Wallet sequence")
    elif case == "store-resume":
        check(count("turnip-seed") == [11, 10] and count("bean-seed") == [4, 3] and
              world["Wallet"]["Gold"] == {"0": 20} and
              [p["ItemId"] for p in world["Shop"]["Purchases"]] == ["turnip-seed", "bean-seed"],
              "Both purchases registered once after restart")
    elif case in ("store", "unavailable"):
        bought = case == "store"
        check(count("turnip-seed") == [11 if bought else 10, 10] and
              world["Wallet"]["Gold"] == {"0": 80 if bought else 100} and
              len(world["Shop"]["Purchases"]) == int(bought), "Saved seeds, wallet and purchase count")
        if not bought:
            pos = players[1]["ResumePosition"]
            check(players[1]["ResumeLocationId"] == "Town" and pos["X"] == 44 and pos["Y"] == 57.25,
                  "Original position after unavailable door")
    elif case == "center-build":
        check(world["Restoration"]["Slots"] == {"17": [0, 1, 2, 3]} and count("wood")[0] == 10
              and count("cc-709")[0] == 0 and [f["Item"]["Quantity"] for f in world["ItemFlows"]] == [99, 99, 99, 10],
              "Four consecutive construction donations from a single menu")
    elif case == "vault-menu":
        state = world["Restoration"]
        check(world["Wallet"]["Gold"]["0"] == 7500 and 4 not in state["RestoredRooms"]
              and all(state["Slots"][str(i)] == [0] for i in range(23, 27)), "Vault charged once, awaiting sleep")
    elif case == "dock-pair":
        state = world["Restoration"]
        check(state["Repairs"] == [337, 709, 787] and state["FerryReady"] and not state["BoatPassengers"]
              and not any(bags["player:1"][9:12]) and world["Calendar"]["DayId"] == 128 and
              [f["RuleReference"] for f in world["ItemFlows"]] == ["boat:787", "boat:709", "boat:337"],
              "Both players see the boat after one night and three debits")
    elif case == "sail-pair":
        check(world["Restoration"]["BoatPassengers"] == [1, 2] and world["Wallet"]["Gold"] == {"0": 500}
              and all(p["ResumeLocationId"] == "BoatTunnel" and p["ResumePosition"]["X"] == 6
                      and p["ResumePosition"]["Y"] == 9.25
                      for p in players.values()), "Two paid ferry tickets and two free returns")
    elif case == "boat-ferry":
        check(players[1]["ResumeLocationId"] == "BoatTunnel" and world["Wallet"]["Gold"] == {"0": 1500}
              and world["Restoration"]["FerryReady"] and world["Restoration"]["BoatPassengers"] == [1],
              "One paid ferry ticket and a free return")
    elif case == "boat-repair":
        state = world["Restoration"]
        check(state["Repairs"] == [337, 709, 787] and not state["FerryReady"] and
              not any(bags["player:1"][9:12]) and
              [f["RuleReference"] for f in world["ItemFlows"] if f["RuleReference"].startswith("boat:")] ==
              ["boat:787", "boat:709", "boat:337"], "Saved boat parts, costs and overnight gate")
    elif case in ("center-offer", "center-return"):
        check(world["Restoration"]["Slots"] == {"17": [0]} and count("wood") == [10, 10],
              "One 99-wood donation with no duplicate withdrawal")
    elif case in ("center-scroll", "wizard-visit"):
        state = world["Restoration"]
        check(state["ScrollDays"] == {"1": 5} and state["Readers"] == ([1] if case == "wizard-visit" else []),
              "Authoritative note and translation progress")
    elif case in ("passenger-bus", "passenger-bus-separate"):
        owner = "1" if case.endswith("-separate") else "0"
        pos = players[1]["ResumePosition"]
        check(players[1]["ResumeLocationId"] == "BusStop" and pos["X"] == 22 and 10 <= pos["Y"] <= 10.25 and
              world["Wallet"]["Gold"] == {owner: 500}, "One paid bus ride, free return and saved balance")
    elif case in ("mine-race", "mine-resume"):
        check(all(p["ResumeLocationId"] == "Mine" and p["Mine"]["Deepest"] == 2 and
                  p["Skills"]["Mining"]["Experience"] == 10 for p in players.values()), "Saved mining progress")
        check(world["TeamFlags"]["mine.target.UndergroundMine1"]["Value"] == "1/0" and
              "mine.target.UndergroundMine2" not in world["TeamFlags"], "Independent encounter per floor")
        combat = [players[n]["Skills"]["Combat"]["Experience"] for n in (1, 2)]
        kills = [players[n]["Activity"]["Stats"]["MonstersDefeated"]["Value"] for n in (1, 2)]
        check(sorted(kills) == [0, 1] and combat == [5 * k for k in kills], "Only the winner earns a kill and combat XP")
        check(not entities["Drops"] and sorted(count("ore")) == [0, 1], "Single ore across both inventories")
        expected = [f"REWARDS {ore} {xp} 10 2" for ore, xp in zip(count("ore"), combat)]
        check(len(logs) == 2 and all(line in log.splitlines() for log, line in zip(logs, expected)),
              "Both clients must see their own persisted rewards")
        if initial is not None:
            for a, b in zip(initial["Players"], world["Players"], strict=True):
                check(all(a[key] == b[key] for key in ("Id", "Skills", "Mine", "Activity")), "Repeat rewards after reload")
            check(initial["Entities"]["Inventories"] == entities["Inventories"], "Pickup changed on reload")
    elif case in ("mine-floor", "mine-duo"):
        check(players[1]["ResumeLocationId"] == "Mine" and players[1]["Vitals"]["Health"] == 99 and
              world["TeamFlags"]["mine.target.UndergroundMine1"]["Value"] == "1/0",
              "Mine exit, player damage and defeat must be saved")
        if case == "mine-duo":
            check(players[2]["ResumeLocationId"] == "Mine" and players[2]["Vitals"]["Health"] == 100,
                  "Peer returned unhurt")
    elif case == "travel":
        check(all(p["ResumeLocationId"] == "Farm" and p["ResumePosition"]["X"] == 77
                  and p["ResumePosition"]["Y"] == 17.25 for p in players.values()), "Return to farm")
    print(f"PASS {case}  world={world['WorldId']}  revision={world['Revision']}", flush=True)
    return world["WorldId"]


def run(case, work, output, executable):
    folder = output / case
    folder.mkdir()
    source = {"center-return": "center-offer", "mine-resume": "mine-race", "intro-return": "intro-complete", "rejoin": "cultivate", "store-resume": "store",
              "resident-gift-resume": "resident-gift"}.get(case, case)
    save = output / source / "world"
    log = folder / "server.log"
    print(f"Running {case}", flush=True)
    if case == source and case != "demo":
        subprocess.run(["dotnet", work / "fixtures/ValleyServer.Lan.GameTests.Fixtures.dll", case, save],
                       cwd=work, check=True)
    initial = read_snapshot(save) if case in DENIED or case == "mine-resume" or case.startswith("resident-gift") else None
    command = [executable] if executable else ["dotnet", work / "server/ValleyServer.Lan.dll"]
    if case == "demo":
        command.extend(["--new-scenes", "--new-wallet", "separate", "--new-players", "4"])
    with log.open("w") as stream:
        server = subprocess.Popen([*command, "--data", save], cwd=folder,
                                  stdout=stream, stderr=subprocess.STDOUT)
    clients = {}
    logs = []
    try:
        wait_for(server, log, "UDP 127.0.0.1:24642", 20)
        for role in (("1",) if case in SOLO else ("1", "2")):
            name = folder / f"client-{role}.log"
            home = work / f"{case}-{role}"
            home.mkdir()
            env = dict(os.environ, HOME=str(home), XDG_CONFIG_HOME=str(home / ".config"),
                       ROLE=role, CASE=case, SYNC_DIR=str(folder), DYLD_LIBRARY_PATH=str(work))
            with name.open("w") as stream:
                clients[name] = subprocess.Popen(["./runner", "./libhostfxr.dylib", "./client.dll"],
                    env=env, cwd=work, stdout=stream, stderr=subprocess.STDOUT)
            wait_for(clients[name], name, f"JOINED {role} ", 90)
        deadline = time.monotonic() + (460 if case == "harvest" else 200 if case in ("boat-ferry", "boat-repair", "wizard-visit", "intro-complete", "harvest", "travel", "town-tour", "coast", "inland") else 80)
        while any(proc.poll() is None for proc in clients.values()):
            check(server.poll() is None, f"Server stopped. See {log}")
            for name, proc in clients.items():
                text = name.read_text(errors="replace")
                check("FAILED " not in text and "NETWORK_ERROR" not in text
                      and (proc.poll() is None or "RETURNED_TO_TITLE" in text), f"{name}\n{text[-1200:]}")
            check(time.monotonic() < deadline, f"Clients timed out. See {folder}")
            time.sleep(.1)
        for name, proc in clients.items():
            text = name.read_text(errors="replace")
            # A normal macOS game exit can terminate its own process via SIGKILL.
            check(proc.returncode in (0, -signal.SIGKILL) and "ASSEMBLY 1.6.15." in text
                  and "NETWORK_ERROR" not in text and "Exception" not in text
                  and f"PASS {case}\nRETURNED_TO_TITLE" in text, f"{name}\n{text[-1200:]}")
            logs.append(text)
        if case == "drop":
            positions = [re.search(r"^POSITION (.+)$", text, re.MULTILINE)[1] for text in logs]
            check(positions[0] == positions[1], f"Inconsistent drop positions {positions}")
    finally:
        for client in clients.values():
            stop(client, signal.SIGTERM)
        stop(server, signal.SIGINT)
    check(server.returncode == 0, f"Server exit {server.returncode}. See {log}")
    return validate_world(case, save, logs, initial)


def private_address(value):
    address = ipaddress.IPv4Address(value)
    if not any(address in ipaddress.ip_network(cidr)
               for cidr in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16")):
        raise argparse.ArgumentTypeError("Use the private IPv4 address of your test server")
    return address


def lan_endpoint(value):
    host, _, port = value.partition(":")
    if not re.fullmatch(r"[0-9]{1,5}", port) or not 1 <= int(port) <= 65535:
        raise argparse.ArgumentTypeError("Use PRIVATE_IP:PORT with a UDP port from 1 to 65535")
    return private_address(host), int(port)


def parse_options(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--continue-journey", type=Path, metavar="EVIDENCE",
                        help="Advance a completed ordinary farm from this runner's local journey directory")
    parser.add_argument("--forage-journey", choices=("spring", "race", "timber", "year", "bus", "pantry", "crops", "crafts",
                        "fishing", "lake", "ranch", "coop", "well", "cart", "minerals", "capital", "center", "island"),
                        help="Start two ordinary farmhands on day 1. The island route covers all six rooms and both trips.")
    parser.add_argument("--npc-network", action="store_true",
                        help="Run a two-peer resident schedule test and restart on temporary loopback ports")
    parser.add_argument("--network", action="store_true",
                        help="Also test two and four headless loopback sessions on temporary ports")
    parser.add_argument("--lan-p1", type=lan_endpoint, metavar="PRIVATE_IP:PORT",
                        help="Join one disposable LAN farm for a case or a single journey step. Modifies that farm.")
    parser.add_argument("--coop-step", action="append", choices=COOP_STEPS,
                        help="One coop stage on the same two-player LAN test farm. Requires --lan-p1.")
    parser.add_argument("--well-step", action="append", choices=WELL_STEPS,
                        help="One well stage on the same two-player LAN test farm. Requires --lan-p1.")
    parser.add_argument("--lan-four", type=private_address, metavar="PRIVATE_IP",
                        help="Join a fresh four-player test farm on UDP 24642 and advance it by one day")
    parser.add_argument("--network-case", action="append", choices=(*NETWORK_CASES, *LAN_FOLLOWUPS, "p1", "ranch-controls", "menus"),
                        help="Select headless cases and their restart checks. Use p1, ranch-controls or menus for local groups.")
    parser.add_argument("--impaired", action="store_true",
                        help="Inject per-player delay, loss and duplicates on loopback only. Implies --network")
    parser.add_argument("--days", type=int, help="Run 1 to 1120 nights in the four-player case. Implies --network")
    parser.add_argument("--windowed", action="store_true",
                        help="Launch one or two game windows with audio. May take keyboard focus and requires UDP 24642.")
    parser.add_argument("--game", type=Path, default=DEFAULT_GAME)
    parser.add_argument("--server", type=Path, help="Run the network suite against a published server, or use it with --windowed")
    parser.add_argument("--case", action="append", choices=(*CASES, "locked-travel"),
                        help="Repeat to select cases. locked-travel checks all three exits. intro-probe observes day 5 town entry only")
    args = parser.parse_args(argv)
    if args.lan_p1:
        routes = {"p1": args.network_case, "coop": args.coop_step, "well": args.well_step}
        selected = [(route, step) for route, steps in routes.items() for step in (steps or ())]
        if (args.lan_four or args.forage_journey or args.npc_network or args.network or args.impaired or
                args.windowed or args.server or args.case or args.days is not None or
                len(selected) != 1 or (args.network_case and args.network_case[0] not in LAN_CASES)):
            parser.error("--lan-p1 requires one --network-case, --coop-step or --well-step, plus optional --game")
        args.lan_route, args.lan_step = selected[0]
    elif args.coop_step or args.well_step:
        parser.error("--coop-step and --well-step require --lan-p1 and a disposable LAN farm")
    elif args.network_case:
        selected = set(args.network_case)
        if selected.intersection(LAN_FOLLOWUPS):
            parser.error("Local follow-up cases run with the corresponding base case")
        if "p1" in selected:
            selected.update(P1_CASES)
        if "ranch-controls" in selected:
            selected.update(RANCH_CASES)
        if "menus" in selected:
            selected.update(MENU_CASES)
        args.network_case = [case for case in NETWORK_CASES if case in selected]
    if args.continue_journey and args.forage_journey not in forage_journey.EXTENSIONS:
        parser.error("--continue-journey requires a longer --forage-journey route")
    if args.forage_journey and (args.npc_network or args.lan_four or args.windowed or args.case or args.network or
                                args.network_case or args.days is not None):
        parser.error("--forage-journey accepts only --game, --server, --impaired and --continue-journey")
    if args.npc_network and (args.lan_four or args.windowed or args.case or args.network or
                             args.network_case or args.impaired or args.days is not None):
        parser.error("--npc-network accepts only --game and --server")
    if args.lan_four and (args.windowed or args.network or args.network_case or args.impaired or
                          args.days is not None or args.server or args.case):
        parser.error("--lan-four connects to an existing test host. Only --game can be combined with it.")
    if not args.windowed and args.case:
        parser.error("--case selects the interactive suite. Use --windowed to open game windows.")
    if args.days is not None and (not 1 <= args.days <= 1120 or args.network_case and "four" not in args.network_case):
        parser.error("--days requires 1 to 1120 nights and the four-player case")
    if (args.network or args.network_case or args.days or args.impaired) and args.windowed:
        parser.error("Headless network options and --windowed are mutually exclusive")
    return args


def main():
    args = parse_options()
    network = args.network or args.network_case or args.days or args.impaired
    if not args.windowed:
        # Some CI hosts disallow even lowering our own scheduling priority.
        with suppress(PermissionError):
            os.nice(10)
    cases = set(args.case or CASES)
    # An observation of host-only story behavior is not a passing story test.
    if not args.case:
        cases.discard("intro-probe")
    if "locked-travel" in cases:
        cases.update(LOCKED)
    if "intro-return" in cases:
        cases.add("intro-complete")
    if "center-return" in cases:
        cases.add("center-offer")
    if "mine-resume" in cases:
        cases.add("mine-race")
    if "store-resume" in cases:
        cases.add("store")
    if "resident-gift-resume" in cases:
        cases.add("resident-gift")
    if "rejoin" in cases:
        cases.add("cultivate")
    base = ROOT / "dist/lan-game-tests"
    base.mkdir(parents=True, exist_ok=True)
    resume = None
    if args.continue_journey:
        output = args.continue_journey.expanduser().resolve(strict=True)
        saved = output / "spring/world"
        if (output.parent != base.resolve() or saved.resolve() != saved or
                not (output / "journey.jsonl").is_file() or (output / "journey.jsonl").is_symlink()):
            parser.error("Expected a local journey with its own ordinary farm and evidence log")
        resume = read_snapshot(saved, pair=True)
    else:
        output = Path(tempfile.mkdtemp(dir=base))
    print(f"Evidence {output}", flush=True)
    with tempfile.TemporaryDirectory(prefix="valley-game-test-") as tmp:
        work = Path(tmp)
        server = args.server.expanduser().resolve(strict=True) if args.server else None
        stage(args.game.expanduser().resolve(), work, server, args.windowed, lan_only=bool(
            args.lan_four or args.lan_p1 or args.forage_journey and server))
        if args.lan_p1:
            lan_p1(work, output, client_environment(work), args.lan_p1, args.lan_step, route=args.lan_route)
            return
        if args.forage_journey:
            env = client_environment(work)

            def run_pair(folder, case, saved, days):
                network_pair(work, folder, None, server, env, case, saved, days=days, impaired=args.impaired)
                return read_snapshot(saved or folder / "world")

            # Record server assembly hashes without usernames or install paths.
            folder = server.parent if server else work / "fixtures"
            if (folder / "app/ValleyServer.Lan.dll").is_file():
                folder = folder / "app"
            binaries = [folder / f"ValleyServer.{name}.dll" for name in ("Lan", "Standalone")]
            build = {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in binaries if p.is_file()}
            return forage_journey.exercise(output, args.forage_journey, run_pair, resume, build)
        if args.lan_four:
            return lan_four(work, output, args.lan_four)
        if args.npc_network:
            fixtures = ["dotnet", work / "fixtures/ValleyServer.Lan.GameTests.Fixtures.dll"]
            env = client_environment(work)
            original = network_pair(work, output, fixtures, server, env, "npc-day")
            (output / "resume").mkdir()
            resumed = network_pair(work, output / "resume", fixtures, server, env, "npc-resume", output / "world")
            check(resumed == original, "Scheduled resident test restarted on a different world")
            return
        if not args.windowed:
            return contracts(work, output, network or server, server, args.network_case, args.days or 1, args.impaired)
        for case in CASES:
            if case not in cases:
                continue
            if case == "rejoin":
                shutil.copytree(output / "cultivate/world", output / "before-restart")
            world = run(case, work, output, server)
            if case == "intro-complete":
                center_id = world
            if case == "intro-return":
                check(world == center_id, "Host progress changed farms on restart")
            if case == "mine-race":
                mine_id = world
            if case == "mine-resume":
                check(world == mine_id, "Mine restart switched farms")
            if case == "store":
                store_id = world
            if case == "store-resume":
                check(world == store_id, "Store restart switched farms")
            if case == "cultivate":
                original = world
            if case == "rejoin":
                check(world == original, "World changed on restart")


if __name__ == "__main__":
    main()
