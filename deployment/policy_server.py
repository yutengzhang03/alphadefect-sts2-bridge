"""Local FP32 AlphaDefect inference for the visible-game bridge."""
from __future__ import annotations

import argparse
import base64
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
    ap.add_argument("--checkpoint", type=Path, default=ROOT / "weights" / "ironclad_ema_v24782.pt")
    ap.add_argument("--threads", type=int, default=4)
    args = ap.parse_args()
    import numpy as np
    import torch
    from sts2env.protocol import parse
    from sts2rl.catalog import Catalog
    from sts2rl.features import Ragged
    from sts2rl.infer import InferEngine
    from sts2rl.model import ModelConfig, PolicyValueNet, load_state, zero_new_vocab

    logs = ROOT / "logs"
    logs.mkdir(exist_ok=True)
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(message)s", handlers=[
        logging.FileHandler(logs / "policy.log", encoding="utf-8"), logging.StreamHandler()])
    checkpoint = args.checkpoint.resolve()
    manifest = json.loads((ROOT / "AlphaDefect-Public/weights/MANIFEST_v6.json").read_text(encoding="utf-8"))
    expected = next(x for x in manifest if x["file"] == "ironclad_ema_v24782.pt")
    checksum = hashlib.sha256(checkpoint.read_bytes()).hexdigest()
    if checksum != expected["sha256"]:
        raise RuntimeError("Ironclad checkpoint checksum does not match the official release")
    torch.set_num_threads(args.threads)
    torch.set_num_interop_threads(1)
    blob = torch.load(checkpoint, map_location="cpu", weights_only=True)
    if blob["obs_format"] != 28:
        raise RuntimeError("Expected Ironclad observation format 28")
    net = PolicyValueNet(ModelConfig(**blob["config"]["model"])).eval()
    load_state(net, blob["state"], blob.get("content_names"))
    zero_new_vocab(net, blob.get("vocab_n") or 1873, Catalog().vocab_size)
    engine = InferEngine(net, device="cpu", precision="fp32", threads=args.threads)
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
            self.respond(200, {"ready": True, "model": checkpoint.name, "character": "IRONCLAD",
                "obs_format": 28, "device": "cpu", "precision": "fp32", "requests": counter,
                "uptime_s": round(time.time() - started, 1), "sha256": checksum})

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
                if req.get("character") != "IRONCLAD":
                    raise ValueError("This deployment is configured for Ironclad only")
                raw = base64.b64decode(req["frame"], validate=True)
                obs = parse(raw)
                if int(obs.header[0]) != 28 or obs.num_actions < 1:
                    raise ValueError("Frame format or action count is invalid")
                if np.any(obs.tok_priv):
                    raise ValueError("Live observations must not contain privileged features")
                if not np.isfinite(obs.tok_feats).all() or not np.isfinite(obs.cand_feats).all():
                    raise ValueError("Frame contains nonfinite features")
                t0 = time.perf_counter()
                logits, values = engine.run(Ragged.from_obs([obs], mode=np.ones(1, np.int64)))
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
                result = {"decision_id": req["decision_id"], "action": best, "ranking": ranking,
                          "latency_ms": round(elapsed, 1), "obs_format": 28,
                          "num_actions": obs.num_actions, "frame_sha256": hashlib.sha256(raw).hexdigest()}
                # Exact model input retained for parity checks and reproducing decisions.
                (logs / "last-live-frame.bin").write_bytes(raw)
                (logs / "last-inference.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
                logging.info("decision=%s kind=%s actions=%s best=%s %.1fms", req["decision_id"],
                             int(obs.header[1]), obs.num_actions, ranking[0]["label"], elapsed)
                self.respond(200, result)
            except Exception as exc:
                logging.exception("Inference request failed")
                self.respond(400, {"error": str(exc)})

    logging.info("Ironclad ready: CPU FP32, obs=28, http://127.0.0.1:%s", args.port)
    HTTPServer(("127.0.0.1", args.port), Handler).serve_forever()


if __name__ == "__main__":
    main()
