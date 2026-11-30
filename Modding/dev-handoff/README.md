# Dev handoff: online playtest 2026-11-29

Everything needed to continue the online-client fixes. Source lives in this repo; build/deploy with `build-and-deploy.ps1` (game folder `C:\Program Files (x86)\Steam\steamapps\common\Blasphemous\Modding`). Changelog/patterns: `Modding/NOTES.md` (section "Online playtest 2026-11-29").

Files in this folder:
- `README.md`: this index plus status per bug and what is left.
- `playtest-briefing.md`: log facts from client and host logs and the user's bug list (the input that all diagnoses started from).
- `diagnoses.md`: root cause and plan per bug, condensed from the analysis agents.

Logs used: client log `LogOutput.log` (from the client PC, not in repo); host log `BepInEx\LogOutput.log` in the game folder.
Decompiled vanilla code and the Penitent AnimatorController dump were used for verification but are NOT in the repo (game code). Regenerate with `ilspycmd -t <Type> "<game>\Blasphemous_Data\Managed\Assembly-CSharp.dll"`.

## Status (everything builds: 0 errors; NOTHING tested in game yet)
| # | Bug | Status |
|---|-----|--------|
| 1 | Host attacks not shown on client | Implemented (anim-state sync + behaviour gate). Slash VFX (`PenitentSword.SlashAnimator`) still not replicated |
| 2 | Host/client stuck crouching on client view | Implemented (bools synced every packet, IS_CROUCH resets) |
| 3 | Host heal not shown on client | Animation fixed via anim sync. **Pending:** show remote HP/flasks (nametag text) and heal tint |
| 4 | Prie-dieu on client (no "E", Up activates, no kneel anim) | Implemented. Pending: guest kneel and Altar replication; check whether Down alone still triggers it |
| 5 | Client stuck crouched | Implemented (puppet behaviours no longer touch the client's own Penitent) |
| 6 | Client changes room alone / frozen | Implemented (client doors blocked, host pulls stray client back, SceneReady resend) |
| 7 | Enemies differ on client | Implemented A–C (arena activation, anim drift, WheelCarrier guard) + `[EnemySync][Unregistered]` diagnostic. Read that log next playtest |
| 8 | Shared camera off on client; F9/F10 toggle | Implemented (puppet camera targets, F10 always on, fading top message). Ask user if they meant F9 |
| 9 | Esc menu overlaps vanilla menus on client | Implemented |

## Protocol
`CoopHandshakeCodec.ProtocolVersion` 5 → 6 (`PlayerStateSync` now carries `AnimStateHash`, `AnimNormTime`, `AnimBools`; new packet `PrieDieuAnim = 42`). Host and client must run the same build.

## Next steps
1. Online playtest; collect both logs. Look for `[PuppetGate]` (gated count, uncovered behaviours), `[EnemySync][Unregistered]`, `[DoorTrigger]`, `[CoopNetwork] Ya en escena`.
2. Bug 3 remainder: remote HP/flasks display.
3. Known limitation: the client's hidden local Penitent is still driven by local Rewired input (root of several bugs). Long-term: make it inert or snap it to its puppet.
4. Optional: `LevelManager.ChangeLevel` guard on client (only host-driven loads); test for black screens first.
