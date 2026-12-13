"""Read and compare committed LAN worlds without importing the game test runner."""
import hashlib
import json
import re


def check(ok, description):
    if not ok:
        raise RuntimeError(description)


def digest(world):
    # Bind the next invocation to all saved state including the player bags.
    return hashlib.sha256(json.dumps(world, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def read_snapshot(save, *, pair=False):
    manifest = json.loads((save / "current.json").read_text())

    def generation(entry):
        check(entry and re.fullmatch(r"snapshot-[a-f0-9]{32}\.json", entry["File"]), "Missing or invalid generation")
        data = (save / entry["File"]).read_bytes()
        check(hashlib.sha256(data).hexdigest().upper() == entry["Sha256"], "Snapshot digest")
        return json.loads(data)

    previous = None
    current = generation(manifest["Current"])
    if manifest.get("Previous") is not None:
        previous = generation(manifest["Previous"])
        check(manifest["Previous"]["File"] != manifest["Current"]["File"] and
              previous["WorldId"] == current["WorldId"] and previous["Revision"] <= current["Revision"],
              "Invalid previous generation")
    return (current, previous) if pair else current
