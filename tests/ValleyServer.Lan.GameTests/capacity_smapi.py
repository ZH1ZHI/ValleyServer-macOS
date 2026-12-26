"""Run a pinned, client-only SMAPI test mod in the disposable game-test workspace."""
from hashlib import sha256
from io import BytesIO
import json
from pathlib import Path
import shutil
import subprocess
from zipfile import ZipFile


# GitHub release asset SMAPI-4.5.2-installer.zip (single zip).
DIGEST = "dd01ddca7b566bfe0d3b3d2d03833496abc56c53da976241f2ab443f5484acc4"


def verified(path):
    try:
        if not path.is_file() or path.stat().st_size != 41889142:
            return None
        data = path.read_bytes()
    except OSError:
        return None
    return data if sha256(data).hexdigest() == DIGEST else None


def prepare(work, game, build, installer):
    # Read just the macOS payload. Never run the installer or write to the
    # original game, a user's Mods directory or the vanilla test runtime.
    resources = work / "Resources"
    resources.mkdir()
    (resources / "Content").symlink_to((work / "Content").resolve(), target_is_directory=True)
    target = work / "mixed"
    target.mkdir()
    with ZipFile(BytesIO(installer)) as package:
        data = package.read("SMAPI 4.5.2 installer/internal/macOS/install.dat")
    with ZipFile(BytesIO(data)) as payload:
        for name in payload.namelist():
            if name.startswith("smapi-internal/") or name == "StardewModdingAPI.dll":
                payload.extract(name, target)
    internal = target / "smapi-internal"
    (internal / "config.user.json").write_text(json.dumps({
        "CheckForUpdates": False, "CheckForBlacklistUpdates": False
    }))
    for link in work.iterdir():
        if link.is_symlink() and not link.name.startswith(("client.", "StardewModdingAPI.")):
            (target / link.name).symlink_to(link.resolve())
    shutil.copy2(work / "runner", target / "runner")
    for suffix in ("runtimeconfig.json", "deps.json"):
        source = game / f"Stardew Valley.{suffix}"
        shutil.copyfile(source, target / f"StardewModdingAPI.{suffix}")
    shutil.copyfile(game / "Stardew Valley.deps.json", target / "Stardew Valley.deps.json")
    mod = target / "Mods" / "RosterOverlay"
    mod.mkdir(parents=True)
    (mod / "manifest.json").write_text(json.dumps({
        "Name": "Roster Overlay", "Author": "ValleyServer tests", "Version": "1.0.0",
        "Description": "Draw a local HUD marker and drive the isolated LAN test.",
        "UniqueID": "ValleyServerTests.RosterOverlay", "EntryDll": "RosterOverlay.dll",
        "MinimumApiVersion": "4.5.2"
    }))
    compiler, refs, sources = build
    api = [target / "StardewModdingAPI.dll", *internal.glob("SMAPI.Toolkit*.dll")]
    subprocess.run(["dotnet", compiler, "-nologo", "-target:library", f"-out:{mod / 'RosterOverlay.dll'}",
                    *refs, *(f"-r:{f}" for f in api), *sources, Path(__file__).with_name("RosterOverlay.cs")],
                   cwd=target, check=True)
    return target
