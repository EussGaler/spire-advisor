# Multiplayer display branch

This branch adds local-player multiplayer advice to upstream SpireAdvisor v1.9.0 for STS2 v0.115.0.
The mod version is **1.9.0.1**; the bundled inference server remains upstream 1.9.0.

The 2026-12-16 update includes the upstream save-handle, port selection, shop animation,
Calc6r6 and UI fixes. The six v2.2 weight files are unchanged and remain compatible.
The multiplayer patch is retained across the new language/layout rebuild paths.
Validation for this update: 61 server tests passed (8 external-checkpoint/native-reference tests skipped),
all 776 real-weight synthetic multiplayer cases passed, and the C# local-seat/automation/chest/recovery checks passed.

## Behavior

- The HUD shows the local player's recommendations and the model's win estimate in multiplayer.
- The native top-bar win estimate works in multiplayer and remains visible when F8 hides the HUD.
- Model selection follows the local character, including when the local player is not seat 0.
- Observations use the local seat's view. Teammates' public decks/status and available votes are included;
  their private hand and pile contents are omitted.
- F9 assist, F10 auto-play, and automatic restarts are blocked in multiplayer, even if enabled before
  joining. Automation controls are unavailable in multiplayer settings. Solo automation can still be
  enabled manually after leaving the multiplayer run.
- When a decision is temporarily unavailable, obsolete recommendations and highlights are cleared.
  The last win estimate is held until a fresh decision is available, as during enemy turns in solo.
- Multiplayer treasure lists every offered relic as a vote and does not offer the solo-only Skip action.
- If a multiplayer screen cannot be scanned or encoded, its advice, estimate and highlights are cleared.
  The observer logs the error and retries later without executing a game action or propagating the read error.

The existing six-role checkpoints are reused. These estimates have not been calibrated for multiplayer.
Some multiplayer-specific interactions, including the campfire Mend target picker, are not yet enumerated.
An unsupported selection screen waits for the player rather than performing any action.

## Installation

Build with the upstream `scripts/build_mod.ps1` using the usual local game reference assemblies.
Install its `dist/SpireAdvisor/` contents into `<GameDir>/mods/SpireAdvisor/`.
Keep `SpireAdvisor.config.json`, `models/`, and the configured Python environment when updating.
Do not install a second Workshop copy of SpireAdvisor alongside this branch.

## Validation

The checks do not require a second Steam account or another person:

```powershell
dotnet run --project tests/MultiplayerChecks/MultiplayerChecks.csproj -c Release `
  -p:GameDataDir="<GameDir>/data_sts2_windows_x86_64"
python -B -m pytest server/tests -q
python -B server/tests/test_multiplayer_models.py `
  --models-dir "<your models directory>" --vocab-dir vocab
```

The C# checks use original game runtime assemblies and simulated two-, three-, and four-player
run objects. They cover all nine local seats, decision/action attribution, view reset when returning
to solo, concurrent selection prompts, rejection of teammate input, and actual F9/F10/auto-restart
entry points. Additional checks cover chest opening, multiple relic choices, resolved and empty chests,
and observation fault injection/recovery. No game UI actions are executed by these checks.

The optional Python smoke check uses real six-role weights with synthetic observations: **776 cases**
with the v2.2 weights and the current v0.115.0-compatible catalog (unchanged model IDs). These include the original 108 map/combat seat cases,
all 43 multiplayer-only/ally-target card definitions, all 102 Ancient relics including Neow choices,
15 shared/Ancient event definitions with votes, and chest opening/voting/awarded/empty snapshots.
Dynamic Ancient option keys also exercise the live encoder's unknown-key fallback.
It checks automatic character-model selection, finite win estimates, and recommendation output.
It does not establish recommendation quality or validate
Steam networking. Live host/guest networking and shared-screen transitions still need real-session
coverage; automated checks are not presented as an end-to-end multiplayer playtest.

## Upstream updates

Keep `main` aligned with `YuuLuo/spire-advisor`; keep local changes on `multiplayer-display`.

```powershell
git fetch upstream
git switch main
git merge --ff-only upstream/main
git push origin main
git switch multiplayer-display
git merge main
```

After resolving any overlapping changes, rerun the checks and rebuild before installing.

## Attribution

The initial multiplayer decision/seat implementation is adapted from
[hudengfenglai's draft PR #4](https://github.com/YuuLuo/spire-advisor/pull/4)
(commit `685eda364fa4b97ddc5a24bd0dfe9024b9a58e05`). This branch adds the 1.7.4
top-bar integration, multiplayer automation blocks, stale-advice handling, input attribution,
and expanded tests. The upstream MIT license remains in effect.
