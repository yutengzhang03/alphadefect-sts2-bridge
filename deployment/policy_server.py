"""Local FP32 AlphaDefect inference for the visible-game bridge."""
from __future__ import annotations

import argparse
import base64
import gc
import hashlib
import json
import logging
import re
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
import sys
import time

ROOT = Path(__file__).resolve().parents[1]
TREE = ROOT / "AlphaDefect-Public" / "game-v0.114.0"
sys.path.insert(0, str(TREE / "python"))


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", type=int, default=18740)
    ap.add_argument("--registry", type=Path, default=ROOT / "deployment" / "character_models.json")
    ap.add_argument("--log-dir", type=Path, default=ROOT / "logs")
    ap.add_argument("--threads", type=int, default=4)
    args = ap.parse_args()
    import numpy as np
    import torch
    from sts2env.protocol import TokenKind, Zone, parse
    from sts2rl.catalog import Catalog
    from sts2rl.features import Ragged
    from sts2rl.infer import InferEngine
    from sts2rl.model import ModelConfig, PolicyValueNet, load_state, zero_new_vocab

    logs = args.log_dir.resolve()
    logs.mkdir(parents=True, exist_ok=True)
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(message)s", handlers=[
        logging.FileHandler(logs / "policy.log", encoding="utf-8"), logging.StreamHandler()])
    formats = {"IRONCLAD": 28, "SILENT": 23, "DEFECT": 19, "REGENT": 20, "NECROBINDER": 28, "FOOL": 27}
    registry = json.loads(args.registry.read_text(encoding="utf-8-sig"))
    specs = {entry["character"]: entry for entry in registry["models"]}
    if len(registry["models"]) != len(formats) or set(specs) != set(formats):
        raise ValueError("Model registry must contain each of the six supported characters exactly once")
    for character, spec in specs.items():
        if spec["obs_format"] != formats[character]:
            raise ValueError(f"Wrong observation format in registry for {character}")
    model_status: dict[str, dict] = {}
    verified_stats: dict[str, tuple[int, int]] = {}

    def verify_checkpoint(character: str) -> bool:
        spec = specs[character]
        path = (ROOT / spec["path"]).resolve()
        if not path.is_relative_to(ROOT):
            raise ValueError("Registry checkpoint path must remain in the project directory")
        status = {"character": character, "display_name": spec["display_name"], "model": spec["file"],
                  "obs_format": spec["obs_format"], "sha256": spec["sha256"],
                  "installed": path.is_file(), "verified": False, "error": None}
        model_status[character] = status
        if not status["installed"]:
            status["error"] = "Checkpoint file is missing; download the official weights"
            return False
        stat = path.stat()
        signature = (stat.st_size, stat.st_mtime_ns)
        if verified_stats.get(character) == signature:
            status["verified"] = True
            return True
        if stat.st_size != spec["bytes"]:
            status["error"] = "Checkpoint size does not match the official registry"
            return False
        with path.open("rb") as stream:
            digest = hashlib.file_digest(stream, "sha256").hexdigest()
        if digest != spec["sha256"]:
            status["error"] = "Checkpoint SHA256 does not match the official registry"
            return False
        verified_stats[character] = signature
        status["verified"] = True
        return True

    for character in specs:
        if not verify_checkpoint(character):
            logging.warning("%s: %s", character, model_status[character]["error"])
    torch.set_num_threads(args.threads)
    torch.set_num_interop_threads(1)
    catalog = Catalog()
    character_ids = {character: catalog.vocab.index("CHARACTER." + character) for character in specs}
    active_character: str | None = None
    engine: InferEngine | None = None
    model_loads = 0

    def select_model(character: str) -> InferEngine:
        nonlocal active_character, engine, model_loads
        spec = specs[character]
        path = (ROOT / spec["path"]).resolve()
        if not verify_checkpoint(character):
            raise ValueError(f"{character}: {model_status[character]['error']}")
        if active_character == character and engine is not None:
            return engine
        # PolicyValueNet sets process-global features.ATTEND. Keep only one active
        # model so another character's config cannot change the active collation.
        engine = None
        active_character = None
        gc.collect()
        t0 = time.perf_counter()
        blob = torch.load(path, map_location="cpu", weights_only=True)
        if int(blob["obs_format"]) != spec["obs_format"]:
            raise ValueError(f"Checkpoint observation format mismatch for {character}")
        if blob.get("character", character) != character:
            raise ValueError(f"Checkpoint character mismatch for {character}")
        net = PolicyValueNet(ModelConfig(**blob["config"]["model"])).eval()
        load_state(net, blob["state"], blob.get("content_names"))
        with torch.no_grad():
            zero_new_vocab(net, blob.get("vocab_n") or 1873, catalog.vocab_size)
        engine = InferEngine(net, device="cpu", precision="fp32", threads=args.threads)
        active_character = character
        model_loads += 1
        logging.info("Loaded %s: %s obs=%s %.0fms", character, spec["file"], spec["obs_format"],
                     (time.perf_counter() - t0) * 1000)
        return engine

    if model_status["IRONCLAD"]["verified"]:
        select_model("IRONCLAD")
    started = time.time()
    counter = 0

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *a):
            pass

        def respond(self, code: int, payload: dict):
            body = json.dumps(payload, ensure_ascii=False, allow_nan=False).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def do_GET(self):
            if self.path != "/health":
                self.respond(404, {"error": "Not found"})
                return
            available = [c for c, status in model_status.items() if status["verified"]]
            current = specs[active_character] if active_character else None
            self.respond(200, {"service": "alphadefect-policy", "protocol_version": 2,
                "ready": bool(available), "supported_characters": list(specs), "available_characters": available,
                "all_models_verified": len(available) == len(specs), "models": list(model_status.values()),
                "current_character": active_character, "character": active_character,
                "model": current["file"] if current else None, "obs_format": current["obs_format"] if current else None,
                "device": "cpu", "precision": "fp32", "requests": counter, "model_loads": model_loads,
                "uptime_s": round(time.time() - started, 1), "sha256": current["sha256"] if current else None})

        def read_request_body(self) -> bytes:
            """Accept HttpClient's streamed JSON as well as fixed-length requests."""
            limit = 4 * 1024 * 1024
            self.connection.settimeout(15)

            def exact(size: int) -> bytes:
                data = self.rfile.read(size)
                if len(data) != size:
                    raise ValueError("Truncated request body")
                return data

            encoding = self.headers.get("Transfer-Encoding", "").strip().lower()
            if encoding:
                if encoding != "chunked" or self.headers.get("Content-Length") is not None:
                    raise ValueError("Unsupported or ambiguous transfer encoding")
                body = bytearray()
                while True:
                    line = self.rfile.readline(8193)
                    if len(line) > 8192 or not line.endswith(b"\r\n"):
                        raise ValueError("Invalid chunk header")
                    token = line[:-2].split(b";", 1)[0].strip()
                    if not re.fullmatch(rb"[0-9a-fA-F]{1,16}", token):
                        raise ValueError("Invalid chunk size")
                    size = int(token, 16)
                    if size == 0:
                        trailer_bytes = 0
                        while True:
                            trailer = self.rfile.readline(8193)
                            trailer_bytes += len(trailer)
                            if trailer_bytes > 8192 or not trailer.endswith(b"\r\n"):
                                raise ValueError("Invalid chunk trailers")
                            if trailer == b"\r\n":
                                break
                        if not body:
                            raise ValueError("Invalid payload size")
                        return bytes(body)
                    if len(body) + size >= limit:
                        raise ValueError("Invalid payload size")
                    body.extend(exact(size))
                    if exact(2) != b"\r\n":
                        raise ValueError("Invalid chunk terminator")
            size = int(self.headers.get("Content-Length", "0"))
            if not 0 < size < limit:
                raise ValueError("Invalid payload size")
            return exact(size)

        def do_POST(self):
            nonlocal counter
            if self.path != "/infer":
                self.respond(404, {"error": "Not found"})
                return
            try:
                req = json.loads(self.read_request_body())
                character = req.get("character")
                if character not in specs:
                    raise ValueError("Unsupported character; select one of the six released characters")
                spec = specs[character]
                raw = base64.b64decode(req["frame"], validate=True)
                obs = parse(raw)
                if int(obs.header[0]) != spec["obs_format"] or obs.num_actions < 1:
                    raise ValueError(f"Frame format or action count is invalid for {character}; expected {spec['obs_format']}")
                players = (obs.tok_ints[:, 0] == TokenKind.CREATURE) & (obs.tok_ints[:, 2] == Zone.ALLY) & (obs.tok_feats[:, 5] == 1)
                if int(players.sum()) != 1 or int(obs.tok_ints[players, 1][0]) != character_ids[character]:
                    raise ValueError("Frame character does not match the requested model")
                if np.any(obs.tok_priv):
                    raise ValueError("Live observations must not contain privileged features")
                if not np.isfinite(obs.tok_feats).all() or not np.isfinite(obs.cand_feats).all():
                    raise ValueError("Frame contains nonfinite features")
                t0 = time.perf_counter()
                selected_engine = select_model(character)
                model_load_ms = (time.perf_counter() - t0) * 1000
                t0 = time.perf_counter()
                logits, values = selected_engine.run(Ragged.from_obs([obs], mode=np.ones(1, np.int64)))
                scores = logits[0, :obs.num_actions].astype(np.float64)
                if not np.isfinite(scores).any():
                    raise ValueError("Model produced no finite candidate scores")
                probabilities = np.exp(scores - np.max(scores))
                probabilities /= probabilities.sum()
                best = int(np.argmax(scores))
                elapsed = (time.perf_counter() - t0) * 1000
                ranking = [{"action": int(i), "label": obs.labels[i] if i < len(obs.labels) else str(i),
                            "probability": round(float(probabilities[i]), 6)}
                           for i in np.argsort(-scores)[:5]]
                counter += 1
                result = {"decision_id": req["decision_id"], "character": character,
                          "model": spec["file"], "action": best, "ranking": ranking,
                          "latency_ms": round(elapsed, 1), "model_load_ms": round(model_load_ms, 1), "obs_format": spec["obs_format"],
                          "num_actions": obs.num_actions, "frame_sha256": hashlib.sha256(raw).hexdigest()}
                # Exact model input retained for parity checks and reproducing decisions.
                (logs / "last-live-frame.bin").write_bytes(raw)
                (logs / "last-inference.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
                logging.info("character=%s decision=%s kind=%s actions=%s best=%s %.1fms", character,
                             req["decision_id"], int(obs.header[1]), obs.num_actions, ranking[0]["label"], elapsed)
                self.respond(200, result)
            except Exception as exc:
                logging.exception("Inference request failed")
                self.respond(400, {"error": str(exc)})

    logging.info("AlphaDefect ready: CPU FP32, characters=%s, http://127.0.0.1:%s", ",".join(specs), args.port)
    HTTPServer(("127.0.0.1", args.port), Handler).serve_forever()


if __name__ == "__main__":
    main()
