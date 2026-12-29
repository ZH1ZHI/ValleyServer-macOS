#!/usr/bin/env python3
"""Exercise an upgrade and a rollback from a stopped, earned farm on loopback."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile

from farm_snapshot import check, read_snapshot
from run import DEFAULT_GAME, client_environment, network_pair, stage


def snapshot_bytes(farm):
    refs = json.loads((farm / "current.json").read_text())
    return tuple((farm / refs[k]["File"]).read_bytes() if refs.get(k) else None
                 for k in ("Current", "Previous"))


def restore(server, farm, target, world_id, *options, rejected=False):
    p = subprocess.run([server, "--data", farm, "--expect-world", world_id, "--restore-to", target, *options],
                       cwd=target.parent, env={"HOME": str(target.parent), "PATH": "/usr/bin:/bin"},
                       capture_output=True, timeout=45)
    if rejected:
        check(p.returncode != 0 and not target.exists(), "Invalid restore published a destination")
    else:
        p.check_returncode()
        read_snapshot(target)


def check_sales(before, after):
    check(before["WorldId"] == after["WorldId"] and before["Revision"] < after["Revision"],
          "Changed world or stale revision")
    history = before["ItemFlows"]
    check(len(history) == 8 and len(after["ItemFlows"]) == len(history) + 12 and
          after["ItemFlows"][:len(history)] == history, "Shipment history lost or repeated")
    check(after["Wallet"]["Gold"] == {"0": 585} and after["Calendar"]["DayId"] == 4,
          "Unexpected total after two more nights")


def rehearse(old, new, cli, game, output):
    def fingerprint(server):
        return hashlib.sha256((server.parent / "ValleyServer.Lan.dll").read_bytes()).hexdigest()

    check(fingerprint(old) != fingerprint(new), "Use two distinct server builds")
    print(f"Old {fingerprint(old)}\nNew {fingerprint(new)}", flush=True)
    with tempfile.TemporaryDirectory(prefix="valley-upgrade-") as temp:
        work = Path(temp).resolve()
        stage(game, work, None, False, lan_only=True)
        env = client_environment(work)

        def play(label, host, case, save=None):
            folder = output / (label + "-session")
            folder.mkdir()
            network_pair(work, folder, None, host, env, case, save)

        play("collect", old, "spring")
        original = output / "collect-session/world"
        play("sell", old, "spring-market", original)
        before, previous = read_snapshot(original, pair=True)
        check(previous is not None and before["Wallet"]["Gold"] == {"0": 195}, "No paid baseline")
        baseline = snapshot_bytes(original)
        manifest = (original / "current.json").read_bytes()
        upgraded, rollback = output / "upgraded", output / "rollback"
        for label, host, save in (("upgrade", new, upgraded), ("rollback", old, rollback)):
            # Never feed a newer writer's output to the older executable.
            restore(cli, original, save, before["WorldId"])
            check(snapshot_bytes(save) == baseline, "Upgrade copy differs from backup")
            play(label, host, "ranch-funds", save)
            check_sales(before, read_snapshot(save))
            print(f"PASS {label} day 2, 195g -> day 4, 585g", flush=True)
        a, b = read_snapshot(upgraded), read_snapshot(rollback)
        for key in ("Wallet", "Shipping"):
            check(a[key] == b[key], f"{key} changed across builds")
        check(a["Entities"]["Inventories"] == b["Entities"]["Inventories"], "Inventory drift")

    # Corrupt only a third, disposable copy. Default recovery must fail closed.
    damaged, recovered = output / "damaged", output / "recovered"
    restore(cli, original, damaged, before["WorldId"])
    entry = json.loads((damaged / "current.json").read_text())["Current"]
    (damaged / entry["File"]).write_bytes(b"broken")
    restore(cli, damaged, output / "refused", before["WorldId"], rejected=True)
    restore(cli, damaged, recovered, before["WorldId"], "--generation", "previous")
    check(snapshot_bytes(recovered) == (baseline[1], None), "Recovered wrong generation")
    check((original / "current.json").read_bytes() == manifest and snapshot_bytes(original) == baseline,
          "Backup was modified")
    print("PASS explicit previous recovery, original manifest and snapshots unchanged", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for flag in ("old", "new", "cli"):
        parser.add_argument("--" + flag, required=True, type=Path, help="Trusted server executable or CLI launcher")
    parser.add_argument("--game", type=Path, default=DEFAULT_GAME)
    parser.add_argument("--output", type=Path, help="New directory for isolated farms and transcripts")
    args = parser.parse_args()
    if args.output:
        output = args.output.expanduser().resolve()
        output.mkdir(mode=0o700)
    else:
        output = Path(tempfile.mkdtemp(prefix="valley-rollback-")).resolve()
    print(f"Evidence: {output}", flush=True)
    rehearse(*(p.expanduser().resolve(strict=True) for p in (args.old, args.new, args.cli, args.game)), output)
