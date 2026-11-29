"""Check real model HTTP inference against headless game frames."""
import base64
import argparse
import json
import http.client
import os
from pathlib import Path
import struct
import subprocess
import sys
import time
import urllib.error
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
DATA = ROOT / "deployment" / "test-output"
BASE = "http://127.0.0.1:18740"


def verify_all_characters():
    """Real headless frames, independent net.forward baseline, then role-switch parity."""
    import numpy as np
    import torch
    tree = ROOT / "AlphaDefect-Public" / "game-v0.114.0"
    sys.path.insert(0, str(tree / "python"))
    from sts2env.protocol import DecisionKind, parse
    from sts2rl.catalog import Catalog
    from sts2rl.features import Ragged, collate_ragged
    from sts2rl.model import ModelConfig, PolicyValueNet, load_state, zero_new_vocab
    torch.set_num_threads(2)
    torch.set_num_interop_threads(1)
    registry = json.loads((ROOT / "deployment" / "character_models.json").read_text(encoding="utf-8-sig"))
    fixtures = DATA / "multi-character"
    fixtures.mkdir(parents=True, exist_ok=True)
    dotnet = ROOT / "runtime" / "dotnet" / "dotnet.exe"
    dll = tree / "engine" / "Sts2Headless" / "bin" / "Release" / "net9.0" / "Sts2Headless.dll"
    env = dict(os.environ, DOTNET_ROOT=str(dotnet.parent), DOTNET_CLI_TELEMETRY_OPTOUT="1",
               STS2_GAME_DIR=str(ROOT / "runtime" / "game" / "v0.114.0"),
               STS2_USER_DIR=str(ROOT / "runtime" / "headless-user"))
    checks = []
    first_frames = []
    for spec in registry["models"]:
        character = spec["character"]
        blob = torch.load(ROOT / spec["path"], map_location="cpu", weights_only=True)
        net = PolicyValueNet(ModelConfig(**blob["config"]["model"])).eval()
        load_state(net, blob["state"], blob.get("content_names"))
        with torch.no_grad():
            zero_new_vocab(net, blob.get("vocab_n") or 1873, Catalog().vocab_size)
        with (fixtures / f"{character}-engine.log").open("wb") as log:
            proc = subprocess.Popen([str(dotnet), str(dll), "serve"], env=env, cwd=tree,
                                    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=log, bufsize=0)

            def read_exact(size):
                data = bytearray()
                while len(data) < size:
                    part = proc.stdout.read(size - len(data))
                    if not part:
                        raise RuntimeError(f"{character} headless process exited")
                    data.extend(part)
                return bytes(data)

            def request(payload):
                proc.stdin.write((json.dumps(payload) + "\n").encode())
                proc.stdin.flush()
                size = struct.unpack("<i", read_exact(4))[0]
                frame = read_exact(size)
                if struct.unpack_from("<i", frame)[0] == -1:
                    raise RuntimeError(frame[4:].decode("utf-8"))
                return frame

            combat_frames = 0
            try:
                raw = request({"op": "reset", "mode": "run", "character": character, "ascension": 0,
                               "seed": "MULTIROLE20261128", "labels": True, "obs_format": spec["obs_format"],
                               "privileged": False, "route_summary": True, "loop_cut": True, "stall_turns": 20})
                for step in range(50):
                    obs = parse(raw)
                    assert int(obs.header[0]) == spec["obs_format"]
                    assert not obs.done and obs.num_actions > 0
                    with torch.inference_mode():
                        batch = collate_ragged(Ragged.from_obs([obs], mode=np.ones(1, np.int64))).to("cpu")
                        logits, _ = net(batch)
                    expected = int(logits[0, :obs.num_actions].argmax())
                    status, result = call(raw, f"{character}-{step}", character)
                    assert status == 200, result
                    assert result["character"] == character and result["obs_format"] == spec["obs_format"], result
                    assert result["model"] == spec["file"] and result["action"] == expected, result
                    path = fixtures / f"{character}-{step:03d}.bin"
                    path.write_bytes(raw)
                    checks.append({"character": character, "step": step, "decision": obs.decision.name,
                                   "obs_format": spec["obs_format"], "action": expected,
                                   "latency_ms": result["latency_ms"], "model_load_ms": result["model_load_ms"]})
                    if step == 0:
                        first_frames.append((character, raw, expected))
                    if obs.decision == DecisionKind.COMBAT:
                        combat_frames += 1
                    if combat_frames >= 6:
                        break
                    raw = request({"op": "step", "action": expected})
                assert combat_frames >= 6, f"No sufficient combat frames for {character}"
            finally:
                if proc.poll() is None:
                    proc.stdin.write(b'{"op":"close"}\n')
                    proc.stdin.flush()
                    try:
                        proc.wait(timeout=5)
                    except subprocess.TimeoutExpired:
                        proc.kill()
        del net, blob
    # Switch back across every character. This catches cross-model global ATTEND contamination.
    switches = []
    for character, raw, expected in reversed(first_frames):
        status, actual = call(raw, f"switch-back-{character}", character)
        assert status == 200 and actual["action"] == expected and actual["character"] == character, actual
        switches.append({"character": character, "action": actual["action"], "model_load_ms": actual["model_load_ms"]})
    result = {"frames": len(checks), "characters": [spec["character"] for spec in registry["models"]],
              "checks": checks, "switch_back": switches}
    (DATA / "multi-character-endpoint.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
    return result


def call(raw, request_id="endpoint-test", character="IRONCLAD"):
    body = json.dumps({"character": character, "decision_id": request_id,
                       "frame": base64.b64encode(raw).decode("ascii")}).encode()
    req = urllib.request.Request(BASE + "/infer", body, {"Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=10) as response:
            return response.status, json.load(response)
    except urllib.error.HTTPError as error:
        return error.code, json.load(error)


def main():
    global BASE
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=18740)
    parser.add_argument("--all-characters", action="store_true")
    args = parser.parse_args()
    BASE = f"http://127.0.0.1:{args.port}"
    health = json.load(urllib.request.urlopen(BASE + "/health", timeout=5))
    assert health["ready"] and health["service"] == "alphadefect-policy" and health["precision"] == "fp32"
    assert health["all_models_verified"] and len(health["supported_characters"]) == 6
    actions = [json.loads(s) for s in (DATA / "actions.jsonl").read_text(encoding="utf-8").splitlines()]
    checks = []
    index = json.loads((DATA / "frame-index.json").read_text(encoding="utf-8"))
    frames = [(DATA / item["file"], actions[item["step"]]) for item in index]
    for path, expected in frames:
        status, actual = call(path.read_bytes(), path.stem)
        assert status == 200, actual
        assert actual["decision_id"] == path.stem
        assert actual["action"] == expected["action"], (path.name, expected, actual)
        checks.append({"file": path.name, "action": actual["action"], "latency_ms": actual["latency_ms"]})
    raw = bytearray((DATA / "initial.bin").read_bytes())
    bad_format = raw.copy()
    struct.pack_into("<i", bad_format, 0, 27)
    status, invalid = call(bad_format, "bad-format")
    assert status == 400 and "format" in invalid["error"].lower(), invalid
    privileged = raw.copy()
    n = struct.unpack_from("<i", raw, 8)[0]
    privilege_offset = 34 * 4 + n * 5 * 4 + n * 22 * 4
    struct.pack_into("<f", privileged, privilege_offset, 1.0)
    status, hidden = call(privileged, "privileged")
    assert status == 400 and "privileged" in hidden["error"].lower(), hidden
    status, wrong_character = call(raw, "wrong-character", "WATCHER")
    assert status == 400 and "Unsupported character" in wrong_character["error"], wrong_character
    status, mismatched_character = call(raw, "wrong-matching-format", "NECROBINDER")
    assert status == 400 and "character" in mismatched_character["error"], mismatched_character
    body = json.dumps({"character": "IRONCLAD", "decision_id": "chunked-parity",
                       "frame": base64.b64encode(raw).decode("ascii")}).encode()
    connection = http.client.HTTPConnection("127.0.0.1", args.port, timeout=10)
    # An iterator causes real Transfer-Encoding: chunked, matching .NET PostAsJsonAsync.
    connection.request("POST", "/infer", body=iter([body[i:i + 317] for i in range(0, len(body), 317)]),
                       headers={"Content-Type": "application/json"}, encode_chunked=True)
    response = connection.getresponse()
    chunked = json.load(response)
    assert response.status == 200 and chunked["action"] == actions[0]["action"], chunked
    assert chunked["decision_id"] == "chunked-parity"
    connection.close()
    result = {"health": health, "parity_frames": len(checks), "checks": checks,
              "rejects_wrong_format": invalid, "rejects_privileged_features": hidden,
              "rejects_wrong_character": wrong_character, "rejects_same_format_wrong_character": mismatched_character,
              "chunked_parity": chunked}
    if args.all_characters:
        result["multi_character"] = verify_all_characters()
    (DATA / "endpoint-verification.json").write_text(json.dumps(result, indent=2, ensure_ascii=False), encoding="utf-8")
    print(json.dumps({"passed": True, "port": args.port, "parity_frames": len(checks),
                      "chunked_parity": True, "input_rejection_checks": 4,
                      "multi_character_frames": result.get("multi_character", {}).get("frames", 0),
                      "role_switches": len(result.get("multi_character", {}).get("switch_back", [])),
                      "report": str(DATA / "endpoint-verification.json")}, ensure_ascii=False))


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
