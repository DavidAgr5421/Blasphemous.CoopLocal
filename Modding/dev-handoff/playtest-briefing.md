# Online playtest 2026-11-29 — shared briefing
Repo: C:\Users\USUARIO\OneDrive\Documentos\BlasphemousCoop\Blasphemous.CoopLocal (branch diag/online-client). Read Modding/NOTES.md first (recurring bug patterns + round history).
Client log (online client, P2): LogOutput.log from the client PC (not in repo)
Host log: C:\Program Files (x86)\Steam\steamapps\common\Blasphemous\BepInEx\LogOutput.log
Setup: Steam online, host has P1 (+local P2 slot is the online client's slot), client has 1 local player in slot P2. On the client the host's player is a puppet (remote player).

## Log facts
- Client: ~170 NREs. 77x GroundAttackSubStateBehaviour.OnStateUpdate (+ RaiseAttackEvent/OnStateExit/OnStateEnter DMD + DisableClimbAbility coroutine), 62x FallingBehaviour.OnStateUpdate -> PlatformCharacterInput.CancelPlatformDropDown. Likely these vanilla animator behaviours run on the remote-puppet Penitent on the client, where some component is null; throwing every frame -> state logic never completes.
- Client: GameMode stays MENU the whole session ("GetCurrentEnemiesBalanceChart: current Game Mode is 'MENU'", "ChangeMode: ... same! Current game mode: MENU", "Trying to save slot without initializing" on door).
- Client [PuppetDiag]: sr.sprite==null=True right after scene load for both P1/P2 (may just be timing).
- No [DashDiag]/[PuppetDiag-state] lines appear in client log (gated by Debug? CoopSettings Debug=False).
- Room transition: client went through a door in D01Z01S07 -> D01Z01S01 ALONE (client-local Door activated). Host logged "SceneReady slot 1: scene hash mismatch host=38189 client=37899 (host scene 'D01Z01S07'), ignorado". Host later took the door too and "Notificado cambio de escena a clientes: 'D01Z01S01'", but client log never shows receiving it / EnemyFullSync for S01; client input stayed blocked until "[EnemySync] safety unblock (input bloqueado > 20s)".
- Host: prie-dieu used by host 3x; "[StatsSync] healed P2 at Prie Dieu"; "RespawnAll enviado (respawn=True)" ; client got "RespawnAll aplicado". Host: "[Healing] P2 heal button pressed - vanilla's own action-16 gate is currently false (harmless)".
- Host NREs: FoolBehaviour.OnUpdate, WheelCarrierBehaviour.Update (host-side enemy AI after client disconnect?). Client NRE: WheelCarrierAttackBehaviour.OnStateExit.

## User-reported bugs (online, as seen from the client)
1. Host attacks are not shown on the client.
2. Host appears permanently crouching on the client; after some movement the client's own player also starts crouching.
3. Host healing (flask) not registered/shown on client; client->host works.
4. Prie-dieu on client: the "E" prompt doesn't show; client can use prie-dieu by pressing up/down on keyboard. When host uses prie-dieu (and gets teleported/respawn), client doesn't see the prie-dieu animations.
5. Client gets stuck crouched after some actions.
6. Client can walk into another room but host doesn't follow; client is frozen until host goes there.
7. Client doesn't see some enemies the same way as host.
8. Shared camera view isn't active on the client; the camera debug toggle has to be re-activated with F9; the only text should be a simple message at top that fades out.
9. The per-player Esc menu (P2-P4) works, but on the online client it sometimes overlaps with Esc used to close the client's own menus (M map, I inventory).

Rules: verify against current source and (where needed) decompiled vanilla code before asserting a mechanism (see memory: never trust a diagnosis at face value). Game DLL: C:\Program Files (x86)\Steam\steamapps\common\Blasphemous\Blasphemous_Data\Managed\Assembly-CSharp.dll. The repo has a .codegraph index; `codegraph explore "<symbols>"` in the shell works.
