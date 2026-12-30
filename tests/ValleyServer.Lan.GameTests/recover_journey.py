"""Rebuild a separate test farm from the last two fully audited shutdowns."""
import argparse
import gzip
import hashlib
import json
from pathlib import Path
import re
import shutil
from tempfile import mkdtemp

from audit_journey import audit_stops
from farm_snapshot import check, read_snapshot

BASE = Path(__file__).resolve().parents[2] / "dist/lan-game-tests"


def recover(source, base=BASE):
    """Never open an interrupted live save or add to its evidence directory."""
    base = base.resolve()
    check(not source.is_symlink() and source.is_dir() and source.resolve().parent == base,
          "Expected a test directory directly under dist/lan-game-tests")
    source = source.resolve()

    def read(file):
        check(file.is_file() and file.resolve() == file, "Expected a regular local evidence file")
        return file.read_bytes()

    ledger = read(source / "journey.jsonl")
    rows = [json.loads(line) for line in ledger.splitlines()]
    check(len(rows) >= 2 and ledger.endswith(b"\n"), "Expected two or more complete stops")
    target = Path(mkdtemp(prefix="verified-", dir=base))
    archive = target / "checkpoints"
    try:
        archive.mkdir()
        (target / "journey.jsonl").write_bytes(ledger)

        def save_stop(log, revision, sha):
            ids = re.findall(rf"^Shutdown saved revision {revision} \(([a-f0-9]{{32}})\)$", log, re.M)
            check(len(ids) == 1 and re.fullmatch("[A-F0-9]{64}", sha or ""), "Missing shutdown or digest")
            name = f"snapshot-{ids[0]}.json"
            compressed = read(source / "checkpoints" / (name + ".gz"))
            with (archive / (name + ".gz")).open("xb") as out:
                out.write(compressed)
            return dict(File=name, Sha256=sha)

        generations = []
        for row in rows:
            name, case = row.get("directory", row["case"]), row["case"]
            check(re.fullmatch("[a-z0-9-]+", case) and re.fullmatch(case + r"(?:-retry-\d+)?", name)
                  and type(row["revision"]) is int and row.get("digest"), "Invalid stop")
            folder = target / name
            folder.mkdir()
            for file in ("pair.log", "server.log", "network.json"):
                original = source / name / file
                if file != "network.json" or original.exists():
                    (folder / file).write_bytes(read(original))
            if "unchanged_after_interruption" in row:
                # A completed retry can also depend on a login-only stop. Keep
                # its original log and archive so the auditor can check equality.
                revision = row["unchanged_after_interruption"]
                check(type(revision) is int, "Invalid retry revision")
                matches = []
                for path in source.glob("*/server.log"):
                    log = read(path).decode()
                    if f"Shutdown saved revision {revision} (" in log:
                        matches.append((path.parent.name, log))
                check(len(matches) == 1, "Missing or ambiguous retry log")
                prior, log = matches[0]
                check(re.fullmatch(case + r"(?:-retry-\d+)?", prior), "Wrong retry stage")
                (target / prior).mkdir()
                (target / prior / "server.log").write_text(log)
                save_stop(log, revision, row.get("interrupted_sha256"))
            generations.append(save_stop((folder / "server.log").read_text(), row["revision"], row.get("stop_sha256")))

        # Replay all recorded stops before publishing a usable manifest.
        last, _ = audit_stops(target, rows)
        saved = target / "spring/world"
        saved.mkdir()
        manifest = dict(Current=generations[-1], Previous=generations[-2])
        for entry in manifest.values():
            name = entry["File"]
            raw = gzip.decompress((archive / (name + ".gz")).read_bytes())
            check(hashlib.sha256(raw).hexdigest().upper() == entry["Sha256"], "Changed shutdown bytes")
            (saved / name).write_bytes(raw)
        (saved / "current.json").write_text(json.dumps(manifest))
        current, previous = read_snapshot(saved, pair=True)
        check(current == last and previous["Revision"] == rows[-2]["revision"], "Wrong recovery generation")
        check(read(source / "journey.jsonl") == ledger, "Source advanced during recovery")
        return target
    except BaseException:
        shutil.rmtree(target)  # Only this invocation's fresh, incomplete copy.
        raise


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, help="Stopped journey under dist/lan-game-tests")
    print(recover(parser.parse_args().source.expanduser()))
