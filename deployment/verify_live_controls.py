"""Exercise one-step/auto/pause against a visible, already-started Ironclad run."""
import json
from pathlib import Path
import time
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
URL = "http://127.0.0.1:18741"
samples = []

def status(label):
    with urllib.request.urlopen(URL + "/status", timeout=4) as response:
        state = json.load(response)
    samples.append({"label": label, "time": time.time(), **state})
    return state

def command(value):
    request = urllib.request.Request(URL + "/control", data=json.dumps({"command": value}).encode(),
                                     headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(request, timeout=4) as response:
        json.load(response)

try:
    command("pause")
    time.sleep(1)
    before = status("paused_before")
    assert before["state_key"], "Start in a stable, actionable in-game scene"
    assert not before["auto"]
    command("step")
    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        time.sleep(0.3)
        after = status("step_poll")
        if after["error"]:
            raise AssertionError(after["error"])
        if after["steps"] > before["steps"]:
            break
    assert after["steps"] == before["steps"] + 1, "Single step must execute exactly one decision"
    assert after["step_budget"] == 0 and not after["auto"]
    time.sleep(2)
    settled = status("step_stayed_paused")
    assert settled["steps"] == after["steps"], "Single step unexpectedly continued"
    command("auto")
    deadline = time.monotonic() + 20
    while time.monotonic() < deadline:
        time.sleep(0.5)
        running = status("auto_poll")
        if running["error"]:
            raise AssertionError(running["error"])
        if running["steps"] >= settled["steps"] + 2:
            break
    assert running["steps"] >= settled["steps"] + 2, "Auto did not execute multiple decisions"
    command("pause")
    time.sleep(1)
    paused = status("paused_after_auto")
    assert not paused["auto"] and paused["step_budget"] == 0
    time.sleep(3)
    later = status("pause_stable_three_seconds")
    assert later["steps"] == paused["steps"], "An action was dispatched after pause"
    result = {"passed": True, "checks": ["one decision per step", "step remains paused", "auto continues", "pause stops dispatch"], "samples": samples}
except Exception as exc:
    try:
        command("pause")
    except Exception:
        pass
    result = {"passed": False, "error": str(exc), "samples": samples}
finally:
    output = ROOT / "deployment/test-output/live-controls.json"
    output.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps({k:v for k,v in result.items() if k != "samples"}, ensure_ascii=False))
raise SystemExit(0 if result["passed"] else 1)
