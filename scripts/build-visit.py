#!/usr/bin/env python3
"""Build the optional, offline farm evidence reader for a Mac without a repository checkout."""
import argparse
from pathlib import Path
from zipfile import ZipFile, ZipInfo

root = Path(__file__).resolve().parents[1]
source = root / "tests/ValleyServer.Lan.GameTests"
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--output", type=Path, default=root / "dist/record-visit.pyz")
target = parser.parse_args().output
if target.suffix != ".pyz":
    parser.error("Choose a .pyz output file")
target.parent.mkdir(parents=True, exist_ok=True)
with ZipFile(target, "w") as archive:
    # Use fixed timestamps and package only the two read-only modules.
    for name, path in [("__main__.py", source / "record_visit.py"), ("farm_snapshot.py", source / "farm_snapshot.py"),
                       ("LICENSE", root / "LICENSE")]:
        archive.writestr(ZipInfo(name), path.read_bytes())
print(target)
