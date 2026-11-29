# AlphaDefect six-character visible-game deployment

Current source version: **v0.2.3**. This patch reads the live filtered combat-pile selection grid used by Hologram and similar choices. Version 0.2.2 fixed cleared merchant slots; version 0.2.1 added six-character model selection, movable controls, and per-run state reset. The original Ironclad visible-game acceptance and newer checks are recorded separately below; previous DLL hashes do not identify this updated build.

Original Ironclad visible-game acceptance: automatically claimed rewards, selected a card, opened the map, selected the next floor and played in the second combat. F8/F9/F10 were tested through actual keyboard input. F9 executed exactly one card and returned to paused mode. Opening the game's own Escape pause menu also prevented dispatch (count remained 11 over a three-second observation). Reward-screen and combat step/auto/pause checks passed; see `deployment/test-output/live-controls-rewards.json`, `live-controls.json` and `final-live-status.json`. These historical checks do not establish a complete visible-game run or all six characters' UI coverage.

This local deployment adds a C# bridge and in-game controls to the six released AlphaDefect policies. The game remains visible. The bridge starts paused and supports automatic decisions, one decision at a time, pause, and recommendation only.

## Installed target

| Item | Value |
|---|---|
| Workspace | `<project-directory>` |
| Game | Slay the Spire 2 v0.114.0 public-beta, Steam build 26909018 |
| Game directory | `<game-directory>` (resolved from configuration or Steam libraries) |
| Scope | Single-player Ironclad, Silent, Defect, Regent, Necrobinder and Fool |
| Checkpoints | Six official releases listed in `deployment/character_models.json`, each checked by SHA256 |
| Warm-start policy | Ironclad `ironclad_ema_v24782.pt`; subsequent requests select the current character |
| Observation formats | Ironclad 28; Silent 23; Defect 19; Regent 20; Necrobinder 28; Fool 27 |
| Python | Project-local Python 3.12.15 in `.venv` |
| Inference | PyTorch 2.15.0+cpu, FP32, greedy candidate argmax |
| Build SDK | Portable .NET 9.0.321 in `runtime/dotnet` |

The models were trained on v0.111.0 or v0.113.1, as recorded in the registry. The upstream v0.114.0 adaptation aligns content features and preserves legacy observation formats; this does not establish the paper's win rate on the installed version. No search or retraining is enabled.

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
       character/format/checksum checks → selected FP32 policy → candidate index/ranking
```

The bridge executes game actions on Godot's main thread. Inference is asynchronous. Decision IDs, state fingerprints and a control epoch prevent dispatching stale results after pause or a changed state. A single-step budget is consumed once per selected action. A pending card effect may expose another selection; that selection is a separate decision. Pausing stops subsequent dispatch while an already started action finishes normally.

The v0.2.1 counter belongs to the current run. Abandoning a run or entering a new run clears the action count, pending step/auto state and stale recommendations, and returns the controller to paused mode. It is not a persistent cumulative statistic restored across game restarts.

Dragging the panel's title bar moves it; release saves the position and double-click resets it. Visible acceptance passed: a fast title-bar drag moved the panel from (1361, 155.5) to (1361, 436.75), the position was saved, double-click restored the default, and dragging it back to the right succeeded. Existing saved placement also survived game restarts. Event-local pointer coordinates avoid the stale OS-pointer position seen with batched mouse input.

The serial inference service keeps only one active model and lazily replaces it on a character change. This avoids cross-model contamination of the upstream process-global `features.ATTEND` setting. Installed checkpoint hashes are validated and cached against file size and modification time. Health reports the service identifier, protocol version 2, six supported/available characters, per-model hash verification and the currently loaded policy.

The service accepts both fixed-length JSON and bounded HTTP chunked bodies, matching .NET's streaming JSON clients. It rejects the wrong character, wrong observation format, nonfinite features and nonzero privileged features. It binds to loopback. Inference and control services do not call a remote model API.

## Files and commands

- `启动游戏助手.cmd`: normal entry point; invokes `deployment/start.ps1`. `启动铁甲助手.cmd` remains a compatible alias for the same six-character service.
- `deployment/start.ps1`: checks the exact game version, starts the hidden policy process if needed, waits for readiness, and launches through Steam. `-NoGame` only starts the policy service.
- `deployment/build.ps1`: builds the Mod and packages the DLL, manifest, vocabulary, aliases and notices into `dist/AlphaDefectBridge`.
- `deployment/install.ps1`: installs that package into the game's `mods/AlphaDefectBridge`; requires the game to be closed and the version to match.
- `deployment/policy_server.py`: inference service, default port 18740.
- `deployment/character_models.json`: pinned official checkpoint registry, including role, format, URL, size and SHA256.
- `deployment/download_models.py`: downloads all six policies or verifies installed files with `--verify`.
- `mod/AlphaDefectBridge/`: C# bridge implementation.
- `deployment/build-headless.ps1`: builds and runs the headless engine's compatibility self-check.
- `deployment/headless_smoke.py`: Windows single-engine model evaluation; avoids the upstream Linux-specific process selector and executable path assumptions.
- `deployment/verify_policy_endpoint.py`: saved-frame parity, validation rejection and chunked HTTP tests; `--all-characters` adds real headless frames and model-switch checks for all six roles.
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

### Combat-pile selection regression (v0.2.3)

The visible Hologram+ prompt showed three discard cards, but the bridge waited at `NCombatPileCardSelectScreen` because that class deliberately leaves its inherited `_cards` empty. The adapter now reads the grid's full filtered/sorted card list and invokes the screen's normal card-click handler. It preserves selection limits, selected indices, prompt and source metadata, and does not omit options merely because their visual holders are virtualized offscreen. `deployment/test-grid-selections.ps1` passed 12 assertions against the actual production field adapter and actual game UI types, covering empty/stale inherited data, current filtering/order, selected items, min/max/manual confirmation, source/prompt metadata, empty current grids and ordinary static selection screens. This fixture does not launch or change a game.

Visible acceptance passed after restoring the same saved Defect elite encounter: the model played Hologram+, selected Go for the Eyes from the discard choices, and resumed normal combat decisions. The recorded post-selection state had no error and reached turn 8; subsequent visual inspection showed the run had progressed beyond the encounter to floor 31. The user's manually resumed automatic mode was left running. Local evidence is `deployment/test-output/hologram-live-v023.json` (not committed). This verifies the reported selector path, not exhaustive coverage of every special selection.

### Merchant purchase regression (v0.2.2)

Buying `THUNDER` in a visible Defect shop exposed an unconditional access to `MerchantCardEntry.CreationResult.Card` after the game cleared the purchased slot. Normal and fake merchants now resolve only stocked concrete card/relic/potion models and unused card-removal entries; empty, sold or unsupported entries never become observation objects. `deployment/test-merchant-entries.ps1` passed 38 assertions using the actual production resolver and the game's `ClearAfterPurchase` methods on isolated fixtures, including the reported THUNDER slot, restocking, missing underlying card, relic, potion and removal cases. These tests do not change a live game or player saves.

Visible acceptance passed on the same saved Defect run and shop. The game restored the room-entry checkpoint with 109 gold; a single step bought the same THUNDER for 78, leaving 31 gold with no capture error. Recommendation-only then produced a valid "leave shop" decision while remaining paused and making no additional purchase. The installed DLL matched the packaged build. Local reports are `shop-after-purchase-v022.json` and `shop-post-purchase-recommendation-v022.json` in the ignored test-output directory.

### Run lifecycle regression (v0.2.1)

`deployment/test-run-lifecycle.ps1` exercises the actual production controller's pure run-boundary transition through reflection, without starting Godot or changing saves. All 57 assertions passed: same-run frames retain the count, abandoning/cleanup/game-over/menu reset it, a direct replacement with the same seed starts at zero, pending inference is detached immediately, and session-prefixed IDs and callback guards reject old work. Saving/exiting and loading a run starts a new in-memory counter; the count is not persisted across reloads.

Visible regression also passed: a Silent run (session 1, format 23) executed one model-chosen event decision. Abandoning it immediately produced session 2 with zero decisions, no pending step and paused mode. A newly created Defect run became session 3 with zero decisions and format 19; recommendation-only correctly switched the model to Defect without increasing the count. Local evidence is in `silent-before-abandon.json`, `after-abandon.json`, `defect-after-silent-abandon.json` and `defect-recommendation-final.json` under the ignored test-output directory. This validates the reported abandon/new-run regression, not every character's complete visible run.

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

### Six-character model service

- All six official checkpoint files passed SHA256 and size validation.
- 49 real headless frames covering each role's opening event, map and at least six combat decisions matched independent `PolicyValueNet.forward` argmax results exactly; Silent's nested selection was also exercised.
- Switching back through all six roles, ending with Ironclad, preserved the expected actions.
- A format-28 Ironclad frame submitted as Necrobinder was rejected by the observed character identity check, even though both roles use the same format number.
- New-role load time measured roughly 0.12–0.30 seconds; subsequent inference roughly 5–18 ms in these fixtures. These are local test measurements, not guarantees.
- Evidence: `deployment/test-output/multi-character-endpoint.json` and `endpoint-verification.json`. This verifies policy selection and inference, not complete visible-game runs for the other five characters.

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

Existing workshop Mod files were retained, with other Mods temporarily disabled during the initial verification. UnlockTheSpire was subsequently enabled at the user's request. Its actual unlock button was clicked; the Mod logged "Unlocked all!" and the six character choices were visibly available. Compatibility with other Mods is not established. The profile-specific one-off Mod isolation script is intentionally excluded from this repository. Use the game's Mod management UI to select the desired Mods.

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
- [Official weight releases](https://github.com/hmty-CHEN/AlphaDefect-Public/releases); exact per-character assets and SHA256 values are pinned in `deployment/character_models.json`.
- [v0.114.0 adaptation](https://github.com/hmty-CHEN/AlphaDefect-Public/tree/main/game-v0.114.0).
- [STS2MCP](https://github.com/Gennadiyev/STS2MCP), MIT, used as a reference for visible-game action routing. Calls in this bridge were checked against the installed v0.114.0 game APIs. Its notice is retained in `mod/AlphaDefectBridge/Actions/THIRD_PARTY_NOTICE.txt` and the installed package.

AlphaDefectBridge is a local integration created for this deployment, not the authors' unreleased livestream Mod. The local game DLLs and extracted assets come from the user's installed copy; they are not part of the MIT-licensed source package.
