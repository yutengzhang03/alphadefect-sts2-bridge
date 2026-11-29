"""Download or verify the six official policies, never committing weight files."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import tempfile
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
REGISTRY = Path(__file__).with_name("character_models.json")


def digest(path: Path) -> str:
    value = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            value.update(chunk)
    return value.hexdigest()


def main() -> None:
    registry = json.loads(REGISTRY.read_text(encoding="utf-8"))
    models = registry["models"]
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--verify", action="store_true", help="Only check files already on disk")
    parser.add_argument("--character", choices=[m["character"] for m in models], action="append")
    args = parser.parse_args()
    directory = ROOT / "weights"
    directory.mkdir(exist_ok=True)
    for model in models:
        if args.character and model["character"] not in args.character:
            continue
        filename = model["file"]
        if Path(filename).name != filename or not filename.endswith(".pt"):
            raise ValueError("Invalid checkpoint filename")
        path = directory / filename
        if path.exists():
            if path.stat().st_size != model["bytes"] or digest(path) != model["sha256"]:
                raise RuntimeError(f"Checksum mismatch; move aside the unexpected file before retrying: {path}")
            print(f"Verified {model['character']}: {filename}", flush=True)
            continue
        if args.verify:
            raise FileNotFoundError(path)
        if not model["url"].startswith("https://github.com/hmty-CHEN/AlphaDefect-Public/releases/download/"):
            raise ValueError("Unexpected checkpoint source")
        temporary: Path | None = None
        try:
            with tempfile.NamedTemporaryFile(dir=directory, suffix=".download", delete=False) as output:
                temporary = Path(output.name)
                request = urllib.request.Request(model["url"], headers={"User-Agent": "AlphaDefectBridge-setup"})
                with urllib.request.urlopen(request, timeout=60) as response:
                    for chunk in iter(lambda: response.read(1024 * 1024), b""):
                        output.write(chunk)
            if temporary.stat().st_size != model["bytes"] or digest(temporary) != model["sha256"]:
                raise RuntimeError(f"Downloaded {filename} does not match its official manifest")
            if path.exists():
                raise FileExistsError(f"Another process created {path}; rerun verification")
            temporary.rename(path)
            print(f"Downloaded and verified {model['character']}: {filename}", flush=True)
        finally:
            if temporary is not None and temporary.exists():
                temporary.unlink()


if __name__ == "__main__":
    main()
