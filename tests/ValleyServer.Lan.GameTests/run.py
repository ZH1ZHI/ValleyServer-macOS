#!/usr/bin/env python3
"""Optional local Netcode contract tests. Only --windowed starts the two interactive clients."""
import argparse
from contextlib import nullcontext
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

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
DEFAULT_GAME = Path.home() / "Library/Application Support/Steam/steamapps/common/Stardew Valley/Contents/MacOS"
NETWORK_CASES = ("pair", "separate", "gift", "four", "cabin", "craft", "barriers", "workshop",
                 "rows", "forage", "storage", "legacy", "sign", "field", "rebase", "outdoors")
CASES = ("cultivate", "rejoin", "chest", "drop", "overnight", "harvest", "forced", "mixed", "travel", "machines", "chat")


def check(ok, description):
    if not ok:
        raise RuntimeError(description)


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
    clang = Path("/Library/Developer/CommandLineTools/usr/bin/clang")
    sysroot = Path("/Library/Developer/CommandLineTools/SDKs/MacOSX.sdk")
    flags = ["-isysroot", sysroot] if sysroot.exists() else []
    subprocess.run([clang if clang.exists() else "clang", *flags, "-arch", "x86_64", HERE / "runner.c",
                    "-o", "runner"], cwd=work, check=True)
    refs = [f"-r:{dll}" for dll in game.glob("System*.dll")]
    refs += [f"-r:{game / name}.dll" for name in ("Microsoft.CSharp", "Stardew Valley",
             "MonoGame.Framework", "StardewValley.GameData", "xTile", "mscorlib", "netstandard")]
    source = [HERE / "Client.cs"] if windowed else [
        HERE / "Contracts.cs", HERE / "Pair.cs", HERE / "Pair.Farming.cs", HERE / "Pair.Objects.cs"]
    if not windowed:
        refs.append(f"-r:{game / 'Lidgren.Network.dll'}")
    subprocess.run(["dotnet", compiler, "-nologo", "-out:client.dll", *refs, *source],
                   cwd=work, check=True)
    if lan_only:
        return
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
    print(transcript, end="", flush=True)
    check(client.returncode == 0, f"Network client exited with code {client.returncode}. See {log}")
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
        if case not in ("pair", "craft", "four", "sign", "outdoors"):
            continue
        resume = "resume" if case == "pair" else case + "-resume"
        saved = folder / "world"
        before = read_world(saved) if case == "four" else None
        (output / resume).mkdir()
        restored = network_pair(work, output / resume, fixtures, server, env, resume, saved, days, impaired=impaired)
        check(created == restored, f"Restart changed the {case} world")
        if before is not None:
            # The four players reconnect in reverse order and leave without
            # taking any actions. Only the connection revisions should advance.
            after = read_world(saved)
            check(after.pop("Revision") > before.pop("Revision"), "Four-player restart did not save")
            changed = sorted(key for key in before.keys() | after.keys()
                             if key not in before or key not in after or before[key] != after[key])
            check(not changed, f"Four-player restart changed saved data: {changed}")


def network_pair(work, output, fixtures, executable, env, case="pair", world=None, days=1, impaired=False):
    if world is None:
        world = output / "world"
        if case != "four":
            subprocess.run([*fixtures, case, world], cwd=work, check=True)
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as endpoint:
        endpoint.bind(("127.0.0.1", 0))
        port = str(endpoint.getsockname()[1])
    server_log = output / "server.log"
    command = [executable] if executable else ["dotnet", work / "fixtures/ValleyServer.Lan.dll"]
    if case == "four":
        command.extend(["--new-players", "4", "--bind", "127.0.0.1"])
    # A published server must run without the SDK, the original game or client loader paths.
    server_env = dict(HOME=str(output), PATH="/usr/bin:/bin") if executable else None
    with server_log.open("w") as stream:
        server = subprocess.Popen([*command, "--data", world, "--port", port], cwd=output, env=server_env, stdout=stream,
                                  stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
    try:
        wait_for(server, server_log, "UDP 127.0.0.1:" + port, 15)
        options = [] if case == "pair" else [case]
        if case in ("four", "four-resume"):
            options.append(str(days))
        timeout = 45 + (days * 6 if case == "four" else 0)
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
    return validate_world(case, world, [], days)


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


def read_world(save):
    manifest = json.loads((save / "current.json").read_text())

    def generation(entry):
        check(entry and re.fullmatch(r"snapshot-[a-f0-9]{32}\.json", entry["File"]), "Missing or invalid generation")
        data = (save / entry["File"]).read_bytes()
        check(hashlib.sha256(data).hexdigest().upper() == entry["Sha256"], "Snapshot digest")
        return json.loads(data)

    current = generation(manifest["Current"])
    if manifest.get("Previous") is not None:
        previous = generation(manifest["Previous"])
        check(manifest["Previous"]["File"] != manifest["Current"]["File"] and
              previous["WorldId"] == current["WorldId"] and previous["Revision"] <= current["Revision"],
              "Invalid previous generation")
    return current


def validate_world(case, save, logs, days=1):
    world = read_world(save)
    entities = world["Entities"]
    bags = {b["Id"]: b["Slots"] for b in entities["Inventories"]}
    players = {p["Id"]: p for p in world["Players"]}

    def count(name):
        return [sum(s["Quantity"] for s in bags[f"player:{n}"] if s and s["DefinitionId"] == name)
                for n in (1, 2)]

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

    if case in ("cultivate", "rejoin"):
        soil = {(t["Position"]["X"], t["Position"]["Y"]): t for t in entities["Soil"] if t["LocationId"] == "Farm"}
        check(len(soil) == 2, "Expected two tilled tiles")
        for n, seed, fertilizer in ((1, "turnip-seed", "fertilizer"), (2, "bean-seed", "retaining-soil")):
            t = soil[59 + n, 18]
            check(t["IsWet"] and t["Crop"]["SeedId"] == seed and t["Crop"]["PlayerId"] == n
                  and t["Fertilizer"]["ItemId"] == fertilizer, "Saved crop")
            check(bags[f"player:{n}"][3]["Instance"]["Charge"] == 5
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
        check(world["Calendar"]["DayId"] == 5 and world["LastSettlement"]["DayId"] == 4, "Four nights")
        conditions_by_day = {}
        for file in save.glob("snapshot-*.json"):
            snapshot = json.loads(file.read_bytes())
            conditions_by_day[snapshot["Calendar"]["DayId"]] = snapshot["Conditions"]
        for day in range(2, 6):
            morning(conditions_by_day[day])
        soil = {t["Position"]["X"]: t["Crop"] for t in entities["Soil"] if t["LocationId"] == "Farm"}
        check(soil[60] is None and soil[61]["LastHarvestDayId"] == 5 and not soil[61]["IsMature"]
              and soil[61]["GrowthDays"] == 0, "Saved regrowth")
        harvests = [f for f in world["ItemFlows"] if f["RuleReference"].startswith("harvest:")]
        check(len(harvests) == 2 and count("turnip") == [1, 0] and count("bean") == [0, 2]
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
    elif case in ("outdoors", "outdoors-resume"):
        locations = {"BusStop", "Town", "Beach", "Mountain", "Railroad", "Backwoods", "Forest"}
        day = 2 if case == "outdoors-resume" else 1
        nodes = entities["Resources"]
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
        check(len(entities["Resources"]) == 11 and all(node["CreatedDayId"] == (2 if node["LocationId"] == "Farm" else 1)
              for node in entities["Resources"])
              and len(world["ItemFlows"]) == 4 and all(f["RuleReference"].startswith("forage:Farm:")
              for f in world["ItemFlows"]), "Forage ledger and daily resources")
    elif case == "field":
        soil = entities["Soil"]
        check(world["Calendar"]["DayId"] == 4 and len(soil) == 3 and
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
              bags["player:2"][3]["Instance"]["Charge"] == 3 and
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
        check(len(entities["Resources"]) == 11 and all(n["CreatedDayId"] == 1 for n in entities["Resources"]),
              "Untouched forage was duplicated or replaced")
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
        check(count("wood") == [7, 10] and bags["player:2"][3]["Instance"]["Charge"] == 5, "Paired items")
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
    elif case == "travel":
        check(all(p["ResumeLocationId"] == "Farm" and p["ResumePosition"]["X"] == 77
                  and p["ResumePosition"]["Y"] == 17.25 for p in players.values()), "Return to farm")
    print(f"PASS {case}  world={world['WorldId']}  revision={world['Revision']}", flush=True)
    return world["WorldId"]


def run(case, work, output, executable):
    folder = output / case
    folder.mkdir()
    save = output / ("cultivate" if case == "rejoin" else case) / "world"
    log = folder / "server.log"
    print(f"Running {case}", flush=True)
    if case != "rejoin":
        subprocess.run(["dotnet", work / "fixtures/ValleyServer.Lan.GameTests.Fixtures.dll", case, save],
                       cwd=work, check=True)
    command = [executable] if executable else ["dotnet", work / "server/ValleyServer.Lan.dll"]
    with log.open("w") as stream:
        server = subprocess.Popen([*command, "--data", save], cwd=folder,
                                  stdout=stream, stderr=subprocess.STDOUT)
    clients = {}
    logs = []
    try:
        wait_for(server, log, "UDP 127.0.0.1:24642", 20)
        for role in ("1", "2"):
            name = folder / f"client-{role}.log"
            home = work / f"{case}-{role}"
            home.mkdir()
            env = dict(os.environ, HOME=str(home), XDG_CONFIG_HOME=str(home / ".config"),
                       ROLE=role, CASE=case, SYNC_DIR=str(folder), DYLD_LIBRARY_PATH=str(work))
            with name.open("w") as stream:
                clients[name] = subprocess.Popen(["./runner", "./libhostfxr.dylib", "./client.dll"],
                    env=env, cwd=work, stdout=stream, stderr=subprocess.STDOUT)
            wait_for(clients[name], name, f"JOINED {role} ", 35)
        deadline = time.monotonic() + (165 if case in ("harvest", "travel") else 80)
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
    return validate_world(case, save, logs)


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--network", action="store_true",
                        help="Also test two and four headless loopback sessions on temporary ports")
    parser.add_argument("--lan-four", type=ipaddress.IPv4Address, metavar="PRIVATE_IP",
                        help="Join a fresh four-player test farm on UDP 24642 and advance it by one day")
    parser.add_argument("--network-case", action="append", choices=NETWORK_CASES,
                        help="Only run these headless cases and their restart checks. Implies --network")
    parser.add_argument("--impaired", action="store_true",
                        help="Inject per-player delay, loss and duplicates on loopback only. Implies --network")
    parser.add_argument("--days", type=int, help="Run 1 to 1120 nights in the four-player case. Implies --network")
    parser.add_argument("--windowed", action="store_true",
                        help="Launch two real game windows with audio. May take keyboard focus and requires UDP 24642.")
    parser.add_argument("--game", type=Path, default=DEFAULT_GAME)
    parser.add_argument("--server", type=Path, help="Run the network suite against a published server, or use it with --windowed")
    parser.add_argument("--case", action="append", choices=CASES, help="Repeat to select cases")
    args = parser.parse_args()
    if args.lan_four:
        if (args.windowed or args.network or args.network_case or args.impaired or
                args.days is not None or args.server or args.case):
            parser.error("--lan-four connects to an existing test host. Only --game can be combined with it.")
        if not any(args.lan_four in ipaddress.ip_network(cidr)
                   for cidr in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16")):
            parser.error("--lan-four requires the private IPv4 address of your test server")
    if not args.windowed and args.case:
        parser.error("--case selects the interactive suite. Use --windowed to open game windows.")
    if args.days is not None and (not 1 <= args.days <= 1120 or args.network_case and "four" not in args.network_case):
        parser.error("--days requires 1 to 1120 nights and the four-player case")
    network = args.network or args.network_case or args.days or args.impaired
    if network and args.windowed:
        parser.error("Headless network options and --windowed are mutually exclusive")
    if not args.windowed:
        os.nice(10)
    cases = set(args.case or CASES)
    if "rejoin" in cases:
        cases.add("cultivate")
    base = ROOT / "dist/lan-game-tests"
    base.mkdir(parents=True, exist_ok=True)
    output = Path(tempfile.mkdtemp(dir=base))
    print(f"Evidence {output}", flush=True)
    with tempfile.TemporaryDirectory(prefix="valley-game-test-") as tmp:
        work = Path(tmp)
        server = args.server.expanduser().resolve(strict=True) if args.server else None
        stage(args.game.expanduser().resolve(), work, server, args.windowed, lan_only=bool(args.lan_four))
        if args.lan_four:
            return lan_four(work, output, args.lan_four)
        if not args.windowed:
            return contracts(work, output, network or server, server, args.network_case, args.days or 1, args.impaired)
        for case in CASES:
            if case not in cases:
                continue
            if case == "rejoin":
                shutil.copytree(output / "cultivate/world", output / "before-restart")
            world = run(case, work, output, server)
            if case == "cultivate":
                original = world
            if case == "rejoin":
                check(world == original, "World changed on restart")


if __name__ == "__main__":
    main()
