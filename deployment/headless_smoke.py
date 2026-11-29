"""Windows single-process AlphaDefect validation; never opens or edits player saves."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import threading
import time

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "AlphaDefect-Public" / "game-v0.114.0"
sys.path.insert(0, str(SOURCE / "python"))

import numpy as np
import torch
from sts2env.protocol import parse
from sts2rl.catalog import Catalog
from sts2rl.features import Ragged
from sts2rl.infer import InferEngine
from sts2rl.model import ModelConfig, PolicyValueNet, load_state, zero_new_vocab


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--seed", default="LOCALIRONCLAD20261128")
    parser.add_argument("--ascension", type=int, default=0)
    parser.add_argument("--steps", type=int, default=3000)
    parser.add_argument("--seconds", type=int, default=300)
    parser.add_argument("--threads", type=int, default=2)
    parser.add_argument("--output", type=Path, default=ROOT / "deployment" / "test-output")
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    checkpoint = ROOT / "weights" / "ironclad_ema_v24782.pt"
    expected = "78ba58312335b1a49823fdaf6aa263ee46f9dae46b5d4753bc609eb671588f20"
    actual = hashlib.sha256(checkpoint.read_bytes()).hexdigest()
    if actual != expected:
        raise ValueError("Checkpoint SHA256 mismatch")
    torch.set_num_threads(args.threads)
    torch.set_num_interop_threads(1)
    blob = torch.load(checkpoint, map_location="cpu", weights_only=True)
    obs_format = int(blob["obs_format"])
    net = PolicyValueNet(ModelConfig(**blob["config"]["model"])).eval()
    load_state(net, blob["state"], blob.get("content_names"))
    with torch.no_grad():
        zero_new_vocab(net, blob.get("vocab_n") or 1873, Catalog().vocab_size)
    infer = InferEngine(net, device="cpu", precision="fp32", threads=args.threads)
    dotnet = ROOT / "runtime" / "dotnet" / "dotnet.exe"
    dll = SOURCE / "engine" / "Sts2Headless" / "bin" / "Release" / "net9.0" / "Sts2Headless.dll"
    env = dict(os.environ,
               DOTNET_ROOT=str(dotnet.parent),
               DOTNET_CLI_HOME=str(ROOT / "runtime" / "dotnet-home"),
               DOTNET_CLI_TELEMETRY_OPTOUT="1",
               STS2_GAME_DIR=str(ROOT / "runtime" / "game" / "v0.114.0"),
               STS2_USER_DIR=str(ROOT / "runtime" / "headless-user"))
    engine_log = (args.output / "engine.log").open("wb")
    proc = subprocess.Popen([str(dotnet), str(dll), "serve"], cwd=SOURCE, env=env,
                            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=engine_log, bufsize=0)
    timer = threading.Timer(args.seconds, proc.kill)
    timer.daemon = True
    timer.start()

    def read_exact(n: int) -> bytes:
        parts = bytearray()
        while len(parts) < n:
            part = proc.stdout.read(n - len(parts))
            if not part:
                raise RuntimeError(f"Engine exited ({proc.poll()}); see engine.log")
            parts.extend(part)
        return bytes(parts)

    def request(payload: dict) -> bytes:
        proc.stdin.write((json.dumps(payload, ensure_ascii=False) + "\n").encode("utf-8"))
        proc.stdin.flush()
        size = struct.unpack("<i", read_exact(4))[0]
        if size < 4 or size > 64 * 1024 * 1024:
            raise ValueError(f"Unexpected frame size: {size}")
        frame = read_exact(size)
        if struct.unpack_from("<i", frame)[0] == -1:
            raise RuntimeError(frame[4:].decode("utf-8"))
        return frame

    start = time.perf_counter()
    durations = []
    decisions = {}
    combat_saved = 0
    saved_frames = []
    steps = 0
    try:
        reset = {"op": "reset", "mode": "run", "character": "IRONCLAD", "ascension": args.ascension,
                 "seed": args.seed, "labels": True, "obs_format": obs_format, "route_summary": True,
                 "privileged": False, "loop_cut": True, "stall_turns": 20}
        (args.output / "reset.json").write_text(json.dumps(reset, indent=2), encoding="utf-8")
        frame = request(reset)
        with (args.output / "actions.jsonl").open("w", encoding="utf-8") as actions:
            for step in range(args.steps):
                obs = parse(frame)
                if int(obs.header[0]) != obs_format:
                    raise ValueError(f"Observation format {obs.header[0]} != checkpoint {obs_format}")
                if step == 0:
                    (args.output / "initial.bin").write_bytes(frame)
                    saved_frames.append({"file": "initial.bin", "step": step})
                if obs.in_combat and combat_saved < 12:
                    (args.output / f"combat_{combat_saved:03d}.bin").write_bytes(frame)
                    saved_frames.append({"file": f"combat_{combat_saved:03d}.bin", "step": step})
                    combat_saved += 1
                if obs.done:
                    break
                if not obs.num_actions:
                    raise RuntimeError(f"No actions at nonterminal decision {obs.decision.name}")
                before = time.perf_counter()
                logits, values = infer.run(Ragged.from_obs([obs], mode=np.ones(1, np.int64)))
                ms = (time.perf_counter() - before) * 1000
                durations.append(ms)
                action = int(np.argmax(logits[0, :obs.num_actions]))
                decisions[obs.decision.name] = decisions.get(obs.decision.name, 0) + 1
                item = {"step": step, "decision": obs.decision.name, "act": obs.act, "floor": obs.floor,
                        "hp": obs.hp, "action": action, "label": obs.labels[action],
                        "actions": obs.num_actions, "inference_ms": round(ms, 3), "value": float(values[0])}
                actions.write(json.dumps(item, ensure_ascii=False) + "\n")
                actions.flush()
                if step < 12 or step % 100 == 0:
                    print(json.dumps(item, ensure_ascii=False), flush=True)
                frame = request({"op": "step", "action": action})
                steps += 1
            obs = parse(frame)
        summary = {"checkpoint": str(checkpoint), "sha256": actual, "game_version": "v0.114.0",
                   "obs_format": obs_format, "precision": "fp32", "device": "cpu", "threads": args.threads,
                   "seed": args.seed, "ascension": args.ascension, "steps": steps,
                   "done": obs.done, "victory": obs.victory, "act": obs.act, "floor": obs.floor, "hp": obs.hp,
                   "decisions": decisions, "seconds": round(time.perf_counter() - start, 3),
                   "median_inference_ms": round(float(np.median(durations)), 3),
                   "p95_inference_ms": round(float(np.percentile(durations, 95)), 3)}
        (args.output / "summary.json").write_text(json.dumps(summary, indent=2, ensure_ascii=False), encoding="utf-8")
        (args.output / "frame-index.json").write_text(json.dumps(saved_frames, indent=2), encoding="utf-8")
        print(json.dumps(summary, indent=2, ensure_ascii=False))
        return 0 if obs.done else 2
    finally:
        timer.cancel()
        if proc.poll() is None:
            try:
                proc.stdin.write(b'{"op":"close"}\n')
                proc.stdin.flush()
                proc.wait(timeout=5)
            except Exception:
                proc.kill()
        engine_log.close()


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    raise SystemExit(main())
