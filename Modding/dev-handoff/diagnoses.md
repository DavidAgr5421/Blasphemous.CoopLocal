# Diagnoses: online playtest 2026-11-29

Verified against current source and decompiled vanilla code. Shared background: on the online client every visible player is a **puppet** (`CoopClientWorldSync`: GameObject + SpriteRenderer + Animator with the real Penitent controller + TextMesh, no collider/tag). The client's own vanilla `Core.Logic.Penitent` is hidden but still simulated from local Rewired input. Client GameMode stays MENU (so `CoopLocal.OnLevelLoaded` returns early; do NOT switch it out of MENU without an explicit IsOnlineClient path). "Trying to save slot without initializing" on the client is harmless (no auto slot; don't fix by assigning one).

## Bugs 1, 2, 3, 5 + client NREs (puppet animator)
- (A) Old sync (`CoopAnimationStates.ApplyAnimation`) set hardcoded bools per state and `Play(name)` only on index change. `IS_CROUCH` was set true by Crouch Down/Crouch Attack and never false; controller has `AnyState -> Crouch Down [If GROUNDED, If IS_CROUCH, IfNot ATTACKING...]`, so after one crouch every grounded state (attack, heal, idle) got overridden. **Fix:** `PlayerStateSync` carries layer-0 `fullPathHash`, normalized time and a bitmask of all bool params (`CoopAnimationStates.SyncedBools`); client writes bools every packet and re-plays the state on change or drift.
- (B) Vanilla Player StateMachineBehaviours ran on puppet animators: `GroundAttackSubStateBehaviour` (`GetComponentInParent<Penitent>` = null → NRE), `FallingBehaviour` (`Core.Logic.Penitent.PlatformCharacterInput.CancelPlatformDropDown` before Start → NRE), `CrouchDownBehaviour` (sets `BeginCrouch=true` on the client's own Penitent → can't move/jump = bug 5), `AttackBehaviour`/`GroundHurtBehaviour` (client's Down plays Crouch Down on puppets), `HealingBehaviour` (PLAYER_LOGIC blocker / StopHeal on client). **Fix:** `MultiPlayer/PuppetBehaviourGate.cs` skips all `Gameplay.GameControllers.AnimationBehaviours.Player*` behaviour callbacks when the animator is a puppet (`CoopClientWorldSync.IsPuppetAnimator`).
- Bug 3 remainder: WorldState has slot 0 HP/flasks but the client only shows its own slot; host HP never drawn. Heal aura VFX comes from the Healing ability, not the animator. Slash arc comes from `PenitentSword.SlashAnimator` (not replicated).

## Bug 4 (prie-dieu)
- Prompt is a vanilla `InputNotifier` shown on `CollisionSensor.OnPenitentEnter` (needs a "Penitent"-tagged collider), so only the hidden mirror could show it. **Fix:** `CoopClientInteractPrompts` drives the prompt by distance from the local puppet.
- Up triggered use because the guest branch of `Interactable_InteractionTriggered_Patch` accepted `GetUpDown(slot)` for remote slots. **Fix:** remote slots accept interact only; client never triggers interactables locally.
- Kneel lives on the prie-dieu's own `interactorAnimator` (Penitent sprite hidden); nothing was sent. **Fix:** packet `PrieDieuAnim` (host samples state in PlayerReposition; client plays a stripped clone and hides the host puppet).

## Bug 6 (rooms)
- `Door_EnterDoor_Coop_Patch` had no online-client guard → hidden mirror entered the door locally. Host dropped the client's SceneReady on hash mismatch with no reply. Host's later scene change was a no-op on the client (already in scene) so no FullSync. **Fix:** block doors on client; host resends its scene to a mismatched client (2 s rate limit, `SendSceneChangeTo`); client resends SceneReady when told to load the scene it's already in.
- The 20 s "safety unblock" in that log was a false positive from the INVENTORY blocker (inventory open), unrelated.

## Bug 7 (enemies)
- A: arena enemies start inactive and are activated by a trigger that never fires on client → client re-activates puppets the host reports alive.
- B: puppet anim replayed only on host hash change → now also corrects drift.
- C: `WheelCarrierAttackBehaviour` callbacks NRE on puppets → guarded (`EnemyPuppetBehaviourGuards.cs`).
- D (open): enemies not created by spawn points are never registered → diagnostic `[EnemySync][Unregistered]` logs them 1 s after load.

## Bug 8 (camera)
- `EnsureCameraTarget` cleared targets and added only the local puppet; `CameraTargetDebugToggle.Apply` added the hidden local Penitent. **Fix:** `ApplyClientCameraTargets(mode)` uses all live puppets; F10 not debug-gated; indicator is a top-center fading message.
- "F9" in the user report: F9 is keyboard reassignment; camera mode is F10. Confirm with user.

## Bug 9 (Esc)
- Client Esc prefix on `UIController.Update` opened the co-op menu and returned false before vanilla could close inventory/map. **Fix:** `VanillaUiBusy` guard + cooldown frames + `LastClosedFrame`.
