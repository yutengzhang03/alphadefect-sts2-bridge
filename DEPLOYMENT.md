# AlphaDefect Ironclad visible-game deployment

Local deployment verified on 2026-11-28 before repository publication. Validated local DLL SHA256: `AE5DB4D62C939FE120B3CDF3B957D32497D8E04A23356DB14993DF249EAB3DF8` (matches the packaged build).

Final visible-game acceptance: automatically claimed rewards, selected a card, opened the map, selected the next floor and played in the second combat. F8/F9/F10 were tested through actual keyboard input. The final F9 executed exactly one card and returned to paused mode. Opening the game's own Escape pause menu also prevented dispatch (count remained 11 over a three-second observation). Both reward-screen and combat step/auto/pause checks passed; see `deployment/test-output/live-controls-rewards.json`, `live-controls.json` and `final-live-status.json`. The game was left open at floor 2, combat turn 3, assistant paused. This is not a claim of a complete visible-game run or exhaustive event coverage.

This local deployment adds a C# bridge and in-game controls to the released AlphaDefect Ironclad policy. The game remains visible. The bridge starts paused and supports automatic decisions, one decision at a time, pause, and recommendation only.

## Installed target

| Item | Value |
|---|---|
| Workspace | `<project-directory>` |
| Game | Slay the Spire 2 v0.114.0 public-beta, Steam build 26909018 |
| Game directory | `<game-directory>` (resolved from configuration or Steam libraries) |
| Scope | Single-player Ironclad |
| Checkpoint | `weights/ironclad_ema_v24782.pt`, official `weights-v6` release |
| Checkpoint SHA256 | `78ba58312335b1a49823fdaf6aa263ee46f9dae46b5d4753bc609eb671588f20` |
| Observation format | Explicitly 28; do not use the upstream Ironclad default 29 |
| Python | Project-local Python 3.12.15 in `.venv` |
| Inference | PyTorch 2.15.0+cpu, FP32, greedy candidate argmax |
| Build SDK | Portable .NET 9.0.321 in `runtime/dotnet` |

The model was trained on v0.113.1. The upstream v0.114.0 adaptation aligns content features and preserves legacy observation formats; this does not establish the paper's win rate on the installed version. No search or retraining is enabled.

## Architecture

```text
Visible Steam game v0.114.0
  └─ AlphaDefectBridge.dll
       ├─ LiveDecisions: real UI capture and game-thread action callbacks
       ├─ ObservationAdapter: shared upstream encoder + live context shims
       ├─ Entry: paused / auto / step / recommend controller and Godot panel
       └─ LocalApi: 127.0.0.1:18741 status and queued controls
                 │ base64 observation frame, decision ID
                 ▼
       Python policy_server.py — 127.0.0.1:18740
       checksum check → parse format 28 → FP32 policy → candidate index/ranking
```

The bridge executes game actions on Godot's main thread. Inference is asynchronous. Decision IDs, state fingerprints and a control epoch prevent dispatching stale results after pause or a changed state. A single-step budget is consumed once per selected action. A pending card effect may expose another selection; that selection is a separate decision. Pausing stops subsequent dispatch while an already started action finishes normally.

The service accepts both fixed-length JSON and bounded HTTP chunked bodies, matching .NET's streaming JSON clients. It rejects the wrong character, wrong observation format, nonfinite features and nonzero privileged features. It binds to loopback. Inference and control services do not call a remote model API.

## Files and commands

- `启动铁甲助手.cmd`: normal entry point; invokes `deployment/start.ps1`.
- `deployment/start.ps1`: checks the exact game version, starts the hidden policy process if needed, waits for readiness, and launches through Steam. `-NoGame` only starts the policy service.
- `deployment/build.ps1`: builds the Mod and packages the DLL, manifest, vocabulary, aliases and notices into `dist/AlphaDefectBridge`.
- `deployment/install.ps1`: installs that package into the game's `mods/AlphaDefectBridge`; requires the game to be closed and the version to match.
- `deployment/policy_server.py`: inference service, default port 18740.
- `mod/AlphaDefectBridge/`: C# bridge implementation.
- `deployment/build-headless.ps1`: builds and runs the headless engine's compatibility self-check.
- `deployment/headless_smoke.py`: Windows single-engine model evaluation; avoids the upstream Linux-specific process selector and executable path assumptions.
- `deployment/verify_policy_endpoint.py`: saved-frame parity, validation rejection and chunked HTTP tests.
- `deployment/verify_live_controls.py`: real-game step/auto/pause checks. It deliberately executes live actions; do not run it on a run you want to leave unchanged.
- `deployment/runtime-manifest.json`, `deployment/requirements-lock.txt`: installed runtime and dependency versions.

From the workspace in PowerShell:

```powershell
.\deployment\build.ps1
# Close the game before installing an updated DLL.
.\deployment\install.ps1
.\deployment\start.ps1
```

The launcher uses Steam's `steam://rungameid/2868840` entry point so the game receives its expected Steam context. Steam must be installed and signed in. Runtime tools remain inside this workspace; no global Python or .NET PATH change is required.

## Verification performed

The reports, raw frames, saved games, and local diagnostic logs named below remain in the original deployment and are intentionally ignored by Git. The verification scripts are tracked; generate new reports when testing your own installation.

### Headless engine and model

- Compiled the upstream v0.114.0 engine successfully with .NET 9; four existing nullable warnings, no errors.
- Compatibility self-check found 184 registered entries / 61 patches with no required members missing. All six character smoke suites reported no exceptions, stalls or out-of-vocabulary keys.
- Ironclad A0, seed `LOCALIRONCLAD20261128`, completed a full headless run with victory: 616 decisions across combat, events, map, rewards, card selections, shop and rest sites.
- Recorded run: 9.411 seconds; CPU FP32 median inference 8.121 ms and p95 15.237 ms with two PyTorch threads. These are measurements from this machine and this run, not guarantees of end-to-end visible-game speed.
- Evidence: `deployment/test-output/summary.json`, `actions.jsonl`, saved `.bin` frames and `frame-index.json`.

### Observation and transport

- Shared-encoder/live-shim parity: 416 frames across three seeds, zero mismatches and zero state mutations after excluding diagnostic header field 12 (`CombatsWon`), which policy features do not consume.
- This parity harness compares the same managed game state and copied decision/UI metadata. It does not by itself validate visible UI capture or action execution.
- HTTP service: all 13 saved observation frames returned the same argmax action as the headless evaluator. Wrong format, privileged features and wrong character were rejected.
- A real `Transfer-Encoding: chunked` request returned the same action as fixed-length input.
- Evidence: `deployment/test-output/observation-parity.json` and `endpoint-verification.json`.

### Visible game

- The bridge loaded in the actual Steam game and displayed its control panel.
- A visible first combat completed successfully after 14 model-directed decisions, including card plays and ending turns.
- Real reward decisions were verified: one step collected gold, then auto collected a card reward and selected a card using the model.
- The control test confirmed exactly one dispatch for a single-step request, remaining paused afterwards, continuing under auto, and no further dispatch during a three-second pause observation.
- F8/F9/F10 keyboard events were exercised through the visible UI.
- Evidence: `deployment/test-output/live-controls.json`; game-side `bridge.log` records the executed choices.

This is not a claim of a complete visible-game run or exhaustive coverage. Rare events, special card/relic interactions, every shop/rest/selection variant, and long-run recovery remain incompletely tested. If an unsupported or waiting screen appears, pause, handle it manually, and resume at a supported decision point.

## Save and Mod isolation

The visible test uses the game's own `modded` save area under its Steam profile. A predeployment backup is retained in `backups/steam-before-alphadefect`. Original Mod settings are backed up in `backups/settings-before-mod-isolation.save`.

Existing workshop Mod files were retained, with those Mods temporarily disabled for this deployment's verification. Their compatibility with AlphaDefectBridge is not established. The profile-specific one-off Mod isolation script is intentionally excluded from this repository. Use the game's Mod management UI to select the desired Mods.

The headless engine uses `runtime/headless-user`, separate from player saves. Its only upstream source modification is an optional `STS2_USER_DIR` override in `game-v0.114.0/engine/Sts2Headless/VirtualFs.cs`. Game assemblies and extracted localization needed for headless tests are cached locally in `runtime/game/v0.114.0`.

## Logs and troubleshooting

- Policy: `logs/policy.log`, `logs/policy-stdout.log`, `logs/policy-stderr.log`.
- Last model input and response: `logs/last-live-frame.bin`, `logs/last-inference.json`.
- Bridge: `<game-directory>/mods/AlphaDefectBridge/bridge.log`.
- Model health: `http://127.0.0.1:18740/health`.
- Bridge status: `http://127.0.0.1:18741/status` while the game and Mod are running.

If the model service stops, rerun the launcher and issue a new step/auto command. If the game updates, the launcher intentionally stops on a version mismatch; rebuild and verify against the new game APIs and rules before proceeding. Repeated execution failure should be investigated from the bridge log instead of continuously retrying.

## Sources and provenance

- [AlphaDefect paper](https://arxiv.org/abs/2611.31076).
- [AlphaDefect-Public](https://github.com/hmty-CHEN/AlphaDefect-Public), local source commit `51b6ccba61d181740a040be0d76874a8f72ad544`, MIT for the project's own code and weights. The repository's `NOTICE.md` identifies third-party materials and confirms that the author's original live-game Mod/driver are not included.
- [Official Ironclad weights-v6 release](https://github.com/hmty-CHEN/AlphaDefect-Public/releases/tag/weights-v6).
- [v0.114.0 adaptation](https://github.com/hmty-CHEN/AlphaDefect-Public/tree/main/game-v0.114.0).
- [STS2MCP](https://github.com/Gennadiyev/STS2MCP), MIT, used as a reference for visible-game action routing. Calls in this bridge were checked against the installed v0.114.0 game APIs. Its notice is retained in `mod/AlphaDefectBridge/Actions/THIRD_PARTY_NOTICE.txt` and the installed package.

AlphaDefectBridge is a local integration created for this deployment, not the authors' unreleased livestream Mod. The local game DLLs and extracted assets come from the user's installed copy; they are not part of the MIT-licensed source package.
