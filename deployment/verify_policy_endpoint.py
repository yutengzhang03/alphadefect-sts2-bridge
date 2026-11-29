"""Check real model HTTP inference against headless game frames."""
import base64
import json
import http.client
from pathlib import Path
import struct
import time
import urllib.error
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
DATA = ROOT / "deployment" / "test-output"
BASE = "http://127.0.0.1:18740"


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
    health = json.load(urllib.request.urlopen(BASE + "/health", timeout=5))
    assert health["ready"] and health["obs_format"] == 28 and health["precision"] == "fp32"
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
    status, wrong_character = call(raw, "wrong-character", "SILENT")
    assert status == 400 and "Ironclad" in wrong_character["error"], wrong_character
    body = json.dumps({"character": "IRONCLAD", "decision_id": "chunked-parity",
                       "frame": base64.b64encode(raw).decode("ascii")}).encode()
    connection = http.client.HTTPConnection("127.0.0.1", 18740, timeout=10)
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
              "rejects_wrong_character": wrong_character, "chunked_parity": chunked}
    (DATA / "endpoint-verification.json").write_text(json.dumps(result, indent=2, ensure_ascii=False), encoding="utf-8")
    print(json.dumps(result, indent=2, ensure_ascii=False))


if __name__ == "__main__":
    main()
