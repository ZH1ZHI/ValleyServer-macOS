"""Read and compare committed LAN worlds without importing the game test runner."""
import gzip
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


def archived_stop(archive, name, sha):
    check(re.fullmatch(r"snapshot-[a-f0-9]{32}\.json", name), "Invalid archived generation")
    data = gzip.decompress((archive / (name + ".gz")).read_bytes())
    check(hashlib.sha256(data).hexdigest().upper() == sha, "Archived stop digest mismatch")
    return json.loads(data)


def archive_stop(save, archive, world):
    """Keep only the shutdown evidence required by the offline replay, outside the live farm."""
    current = json.loads((save / "current.json").read_bytes())["Current"]
    name, sha = current["File"], current["Sha256"]
    check(re.fullmatch(r"snapshot-[a-f0-9]{32}\.json", name), "Invalid stop generation")
    raw = (save / name).read_bytes()
    check(hashlib.sha256(raw).hexdigest().upper() == sha and json.loads(raw) == world,
          "Stopped farm differs from the verified snapshot")
    archive.mkdir(exist_ok=True)
    try:
        with (archive / (name + ".gz")).open("xb") as stream:
            stream.write(gzip.compress(raw, compresslevel=1, mtime=0))
    except FileExistsError:
        pass  # An interrupted run can resume only with the same verified evidence.
    check(archived_stop(archive, name, sha) == world, "Archived world differs from the clean stop")
    return sha
