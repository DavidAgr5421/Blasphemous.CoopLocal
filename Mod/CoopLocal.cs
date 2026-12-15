using System.Collections.Generic;

using CreativeSpore.SmartColliders;

using Framework.FrameworkCore;

using Framework.Managers;

using Gameplay.GameControllers.Camera;

using Gameplay.GameControllers.Penitent;

using Blasphemous.ModdingAPI;

using UnityEngine;



namespace Blasphemous.CoopLocal;



public class CoopLocal : BlasMod

{

    // Round 48: was (1.5f, 0f, 0f) - user reported P2 "sometimes goes back right at a room

    // crossing" after a room transition, i.e. right when P2 gets destroyed and recreated at

    // `p1.transform.position + P2SpawnOffset`. A *fixed* nonzero offset has no way to know

    // whether that point is actually safe in the new room - if the door/spawn point the new room

    // places P1 at happens to be narrow, right against a wall, or near a ledge, +1.5 on the X axis

    // can land P2 inside geometry or over a drop, and Unity's own physics resolution shoving P2

    // back out could easily look like "P2 walked back through the door". Zero offset can never be

    // wrong in that specific way - P1's own position is guaranteed valid (the game just placed

    // P1 there), so spawning P2 at the exact same point removes that failure mode entirely; the

    // two visually separate again within a frame or two once movement resumes.

    private static readonly Vector3 P2SpawnOffset = Vector3.zero;



    // Instancias de jugadores cooperativos

    internal static float LastDoorTransitionTime = -999f;

    internal static Penitent Player2 { get; private set; }

    internal static Penitent Player3 { get; private set; }

    internal static Penitent Player4 { get; private set; }



    internal static Penitent GetPlayer(int index)

    {

        switch (index)

        {

            case 0: return Core.Logic != null ? Core.Logic.Penitent : null;

            case 1: return Player2;

            case 2: return Player3;

            case 3: return Player4;

            default: return null;

        }

    }



    internal static IEnumerable<Penitent> GetAllExtraPlayers()

    {

        if (Player2 != null) yield return Player2;

        if (Player3 != null) yield return Player3;

        if (Player4 != null) yield return Player4;

    }



    internal static bool IsGuestPlayer(Penitent penitent, out int slotIndex)

    {

        slotIndex = -1;

        if (penitent == null) return false;

        if (penitent == Player2) { slotIndex = 1; return true; }

        if (penitent == Player3) { slotIndex = 2; return true; }

        if (penitent == Player4) { slotIndex = 3; return true; }

        return false;

    }



    internal CoopLocal() : base(ModInfo.MOD_ID, ModInfo.MOD_NAME, ModInfo.MOD_AUTHOR, ModInfo.MOD_VERSION) { }



    protected override void OnInitialize()

    {

        DashParryDebugLog.InitializeSession();

        CoopGameConfig.Load();

        DashParryDebugLog.VerboseEnabled = CoopGameConfig.VerboseDebugLog;

        CoopGameConfig.ApplyToRegistry();

        if (CoopGameConfig.IsCoopEnabled && Combat.CoopEnemyScaling.ActiveEnemyMultiplier <= 1.01f && Combat.CoopEnemyScaling.ActiveHealthMultiplier <= 1.01f)

        {

            Combat.CoopEnemyScaling.SetDefaultsForPlayerCount(Mathf.Clamp(CoopGameConfig.PlayerCount, 2, 4));

        }



        SpawnManager.OnPlayerSpawn += OnPlayerSpawn;

        LevelManager.OnLevelLoaded += OnLevelLoaded;
        LevelManager.OnBeforeLevelLoad += OnBeforeLevelLoad_EnemySync;
        LogicManager.GoToMainMenu += OnGoToMainMenu;

        Player2HudFadeSync.Initialize();

        HudLayoutConfig.Load();

        HudLayoutDebugEditor.EnsureCreated();
        CoopSettings.EnsureLoaded();
        CoopUiFontScaler.EnsureCreated();
        CoopUiLayoutEditor.EnsureCreated();
        CoopGuestHeartEffects.EnsureCreated();
        PenitentOrphanGuard.EnsureCreated();
        CoopInputEdgePump.EnsureCreated();
        CoopUpdater.EnsureCreated();
        MultiPlayer.CoopHitEvents.EnsureSubscribed();
        Player2InventoryManager.SyncAllVanillaInventoryToCoopPlayers();



        // Round 52 - debug tool: F10 camera-target cycler (Coop/P1 only/P2 only). Its own

        // driver MonoBehaviour just needs to exist once, independent of P1/P2's own lifecycle -

        // see Camera/Camera.cs for the actual toggle logic.

        CameraTargetDebugToggle.EnsureCreated();



        // Round 57 - panel de debug in-game para ver/ajustar PermanentBonus P1|P2 (F8).

        // Ve Stats/PermanentStatsDebugPanel.cs para la arquitectura y keybindings.

        PermanentStatsDebugPanel.EnsureCreated();




        // Menú de depuración y teletransporte a jefes (F2)

        Combat.BossDebugTeleportManager.EnsureCreated();



        // Configuración de controles persistentes y menú de pausa independiente por jugador

        CoopControlsConfig.EnsureLoaded();

        CoopPlayerPauseMenu.Initialize();



        // Inicialización de subsistemas de red P2P Steamworks

        MultiPlayer.CoopLobbyManager.Initialize();

        MultiPlayer.CoopNetworkManager.Initialize();

        MultiPlayer.CoopClientWorldSync.Initialize();

        PatchSelfTest.RunAll();

    }



    protected override void OnDispose()

    {

        SpawnManager.OnPlayerSpawn -= OnPlayerSpawn;
        DashParryDebugLog.Flush();

        LevelManager.OnLevelLoaded -= OnLevelLoaded;
        LevelManager.OnBeforeLevelLoad -= OnBeforeLevelLoad_EnemySync;
        LogicManager.GoToMainMenu -= OnGoToMainMenu;

        Player2HudFadeSync.Dispose();

        Combat.BossDebugTeleportManager.Dispose();

    }



    // Round 47: the wall cliff-lede fix (SetLayerRecursively, round 46) copies P1's layer onto P2

    // right when OnPlayerSpawn fires - but the user reported walls still not working afterward.

    // GravityScale already proved this exact "P1's own value isn't final until the level actually

    // finishes loading" pattern is real for this game (LevelManager.LoadLevelRoutine only sets

    // GravityScale to 3 on Core.Logic.Penitent *after* load completes, which is why P2 sets its

    // own GravityScale manually above instead of trusting a copy) - P1's layer may well be the

    // same story, just not previously verified. Re-applying the layer copy again once the level

    // has genuinely finished loading (LevelManager.OnLevelLoaded, the real "level fully ready"

    // signal, not just "P1 object exists") costs nothing if the first copy was already correct,

    // and fixes it if it wasn't.

    //

    // Round 54: this used to be SetLayerRecursively(Player2.transform, Core.Logic.Penitent

    // .gameObject.layer) - a single *root* layer stamped onto P2's *entire* hierarchy, including

    // children that are deliberately on a different layer than the root in the source prefab (P1's

    // own "Attack Area" child lives on "Water", not P1's own root "Penitent" layer - confirmed via

    // Combat/Damage.cs's own overlap diagnostic, comparing a real P1 hit's log line against a

    // "phantom" P2 one side by side). Stamping every child to the root layer silently moved P2's

    // Attack Area onto the same layer as its own real Body/DamageArea collider - so

    // ContactDamage.OnTriggerEnter2D (which resolves a touch via whichever collider entered,

    // GetComponentInParent<IDamageable>() - see Combat/ContactDamage.cs) started treating P2's

    // offensive weapon-reach hitbox brushing an enemy as a genuine body touch, applying real

    // contact damage while P2's actual body/DamageArea was nowhere near it - the root cause of the

    // "P2 takes damage from an enemy it's not really touching" reports from rondas 50/53 (that

    // whole earlier investigation, including its diagnostics, is now superseded by this - see

    // ronda 54 below). Fixed by copying every node's layer individually, matching P1's live

    // hierarchy child-for-child (same "Core/Penitent" prefab structure for both, so child order is

    // stable) instead of a single blanket value - this also transparently fixes any other child

    // that's deliberately off the root layer (P1's own "#Abilities" collider is on "Default", also

    // confirmed via the same log comparison) without needing to special-case any of them by name.

    private void OnGoToMainMenu()
    {
        CoopPlayerPauseMenu.CloseMenu();
        CoopGameSetupUI.Hide();
        MultiPlayer.CoopMatchConfigUI.Hide();
        MultiPlayer.CoopPrematchChoiceUI.Hide();
        MultiPlayer.CoopJoinLobbyUI.Hide();
        Player2MenuView.SetActivePlayer(0);
        CoopMenuOwnerBanner.HideAll();

        if (MultiPlayer.CoopLobbyManager.State != MultiPlayer.LobbyConnectionState.Disconnected)
        {
            MultiPlayer.CoopLobbyManager.Instance.LeaveLobby();
        }
    }

    private void OnBeforeLevelLoad_EnemySync(Level oldLevel, Level newLevel)
    {
        MultiPlayer.EnemySyncRegistry.Clear();
        MultiPlayer.EnemySyncWorld.OnSceneChanged();
    }

    private void OnLevelLoaded(Level oldLevel, Level newLevel)
    {
        LastDoorTransitionTime = Time.time;
        DoorTransitionGuard.ResetOnLevelLoaded();
        Reflect.LogSummary();

        bool isMenuScene = (Core.Logic != null && Core.Logic.IsMenuScene())
            || (newLevel != null && !string.IsNullOrEmpty(newLevel.LevelName)
                && newLevel.LevelName.StartsWith("MainMenu", System.StringComparison.OrdinalIgnoreCase));

        if (isMenuScene)
        {
            OnGoToMainMenu();
            MultiPlayer.CoopMainMenuCloser.ResetForMainMenuEntry();
            Player2Input.ResetToMainMenuInput();
            MultiPlayer.CoopClientWorldSync.Instance?.ClearPuppets();
            return;
        }

        MultiPlayer.CoopMainMenuCloser.EnsureClosedInGameplay();

        // Scene-placed enemies (bosses...) get deterministic ids before scaling clones are made and SceneReady is sent.
        if (MultiPlayer.CoopNetworkManager.IsOnlineHost || MultiPlayer.CoopNetworkManager.IsOnlineClient)
            MultiPlayer.EnemySyncRegistry.RegisterScenePlaced();
        Combat.CoopEnemyScaling.OnLevelLoaded();
        MultiPlayer.EnemySyncRegistry.OnLevelLoadedLog();
        MultiPlayer.EnemySyncClient.SendSceneReady();

        Combat.BossDebugTeleportManager.OnLevelLoaded(oldLevel, newLevel);



        if (newLevel != null && !string.IsNullOrEmpty(newLevel.LevelName))

        {

            MultiPlayer.CoopNetworkManager.Instance?.BroadcastSceneChange(newLevel.LevelName);

        }

        MultiPlayer.CoopClientWorldSync.Instance?.ClearPuppets();



        if (Core.Logic == null || Core.Logic.Penitent == null)

        {

            return;

        }

        PrieDieuCoopSync.Reset();

        HudLayoutDebugEditor.EnsureCreated();



        if (Player1DeathState.IsPendingRevive() && PlayerDeathFixShared.AreAnyOtherPlayersAlive(Core.Logic.Penitent))

        {

            PlayerDeathFixShared.PutP1InDownedHiddenState(Core.Logic.Penitent);

        }



        var autoEnterDoors = System.Array.FindAll(Object.FindObjectsOfType<Tools.Level.Interactables.Door>(), d => d != null && d.autoEnter);

        foreach (var extra in GetAllExtraPlayers())
        {
            if (extra != null)
            {
                CopyLayersRecursively(Core.Logic.Penitent.transform, extra.transform);

                int slot = CoopPlayerRegistry.GetPlayerIndex(extra);
                Vector3 safePos = GetSafeGuestArrivalPosition(Core.Logic.Penitent, slot > 0 ? slot : 1, autoEnterDoors);
                extra.transform.position = safePos;
                extra.PlatformCharacterController?.ResetPreviousPosition();

                if (slot > 0 && !Player2DeathState.IsPendingRevive(slot) && !extra.Status.Dead)

                {

                    if (extra.Physics != null)

                    {

                        extra.Physics.EnablePhysics(true);

                        extra.Physics.EnableColliders(true);

                    }

                    if (extra.DamageArea != null)

                    {

                        extra.DamageArea.enabled = true;

                        if (extra.DamageArea.DamageAreaCollider != null)

                        {

                            extra.DamageArea.DamageAreaCollider.enabled = true;

                        }

                    }

                    if (extra.PlatformCharacterController != null)

                    {

                        extra.PlatformCharacterController.enabled = true;

                    }

                    PlayerLogicBlocker.SetBlocked(extra, false);

                }

            }

        }

        DoorTransitionGuard.MarkArrivalDoors(autoEnterDoors);

    }



    // Fired by the game every time P1 spawns/respawns: level load, teleport, death respawn, etc.

    private void OnPlayerSpawn(Penitent p1)

    {

        Penitent_OnUpdate_P2Death_Patch.IsAllDeadEventLaunched = false;

        PlayerDeathFixShared.IsRespawningAllPlayers = false;



        CleanupAllExtraPlayers();



        if (Core.GameModeManager != null && Core.GameModeManager.IsCurrentMode(GameModeManager.GAME_MODES.MENU))

        {

            Player2Input.ResetToMainMenuInput();

            return;

        }



        // Online client: every player (including this PC's own local players) is a puppet driven by the host's
        // WorldState (CoopClientWorldSync). No real guest Penitents are spawned here and the hidden local P1 gets no label.
        if (Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineClient)
        {
            PrepareOnlineClientLocalPlayer(p1);
            return;
        }

        // [SpawnDiag] solo logs: confirma PlayerCount al llegar al spawn de P1 (antes del early return)
        Blasphemous.ModdingAPI.ModLog.Info($"[SpawnDiag] OnPlayerSpawn PlayerCount={CoopGameConfig.PlayerCount} IsCoopEnabled={CoopGameConfig.IsCoopEnabled}", Main.CoopLocal);

        if (!CoopGameConfig.IsCoopEnabled || CoopGameConfig.PlayerCount < 2)

        {

            return;

        }



        if (Player1DeathState.IsPendingRevive() && PlayerDeathFixShared.AreAnyOtherPlayersAlive(p1))

        {

            p1.SpriteRenderer.enabled = false;

            p1.Status.CastShadow = false;

            if (p1.DamageArea?.DamageAreaCollider != null)

            {

                p1.DamageArea.DamageAreaCollider.enabled = false;

            }

        }



        SpawnAllGuestPlayers(p1);
        Player2InventoryManager.SyncAllVanillaInventoryToCoopPlayers();

    }



    private static void CleanupAllExtraPlayers()

    {

        CleanupSinglePlayer(Player2, 1);

        Player2 = null;

        CleanupSinglePlayer(Player3, 2);

        Player3 = null;

        CleanupSinglePlayer(Player4, 3);

        Player4 = null;

    }



    private static void CleanupSinglePlayer(Penitent p, int slot)

    {

        if (p == null) return;

        if (CameraManager.Instance != null && CameraManager.Instance.ProCamera2D != null)

        {

            CameraManager.Instance.ProCamera2D.RemoveCameraTarget(p.transform);

        }

        if (slot >= 1)

        {

            Player2SkillManager.Persist();

            Player2InventoryManager.Persist();

            if (!PlayerDeathFixShared.IsRespawningAllPlayers && !Player2DeathState.IsPendingRevive(slot) && !p.Status.Dead)

            {

                Player2StatsSync.SaveCurrentVitals(p, slot);

            }

        }

        // Drop the destroyed guest from the registry now; the respawn registers the new Penitent (SpawnSingleGuestPlayer).
        if (slot >= 1) CoopPlayerRegistry.UnregisterInstance(slot);
        Object.Destroy(p.gameObject);

    }



    internal static Penitent SpawnPlayer2(Penitent p1, Vector3 spawnPosition)

    {

        SpawnAllGuestPlayers(p1);

        return Player2;

    }



    internal static void SetPlayer(int index, Penitent p)

    {

        switch (index)

        {

            case 1: Player2 = p; break;

            case 2: Player3 = p; break;

            case 3: Player4 = p; break;

        }

    }



    internal static void IgnoreCollisionsBetweenAllPlayers()

    {

        Penitent p1 = Core.Logic != null ? Core.Logic.Penitent : null;

        if (p1 == null) return;



        List<Penitent> all = new List<Penitent> { p1 };

        foreach (var extra in GetAllExtraPlayers())

        {

            if (extra != null) all.Add(extra);

        }

        for (int i = 0; i < all.Count; i++)

        {

            Collider2D[] colsA = all[i].GetComponentsInChildren<Collider2D>(includeInactive: true);

            for (int j = i + 1; j < all.Count; j++)

            {

                Collider2D[] colsB = all[j].GetComponentsInChildren<Collider2D>(includeInactive: true);

                foreach (var ca in colsA)

                {

                    foreach (var cb in colsB)

                    {

                        Physics2D.IgnoreCollision(ca, cb, true);

                    }

                }

            }

        }

    }



    /// <summary>
    /// Online client: the local P1 stays alive but hidden (its sprite is replaced by this PC's puppet). Keep it registered
    /// as P1 and make sure it carries no floating name label (the puppet draws the visible one).
    /// </summary>
    private static void PrepareOnlineClientLocalPlayer(Penitent p1)

    {

        if (p1 == null) return;

        CoopPlayerRegistry.RegisterInstance(0, p1);

        RemoveNameLabel(p1.transform);

    }



    internal static void SpawnAllGuestPlayers(Penitent p1)

    {

        if (Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineClient)

        {

            PrepareOnlineClientLocalPlayer(p1);

            return;

        }



        if (!CoopGameConfig.IsCoopEnabled || CoopGameConfig.PlayerCount < 2)

        {

            return;

        }



        int maxPlayers = Mathf.Clamp(CoopGameConfig.PlayerCount, 2, 4);



        EntityOrientation p1Orientation = (p1 != null && p1.Status != null) ? p1.Status.Orientation : EntityOrientation.Right;

        float forward = (p1Orientation == EntityOrientation.Left) ? -1.0f : 1.0f;

        const float spacing = 0.75f;



        // Solo instanciar jugadores que esten activos localmente o conectados online

        if (CoopGameConfig.Slots[1].IsActiveInGame && !Player2DeathState.IsPendingRevive(1))

        {

            Vector3 p2Pos = p1.transform.position + new Vector3(forward * spacing, 0f, 0f);

            Player2 = SpawnGuestIfNeeded(Player2, p1, 1, p2Pos, p1Orientation);

        }



        if (maxPlayers >= 3 && CoopGameConfig.Slots[2].IsActiveInGame && !Player2DeathState.IsPendingRevive(2))

        {

            Vector3 p3Pos = p1.transform.position + new Vector3(forward * (spacing * 2f), 0f, 0f);

            Player3 = SpawnGuestIfNeeded(Player3, p1, 2, p3Pos, p1Orientation);

        }



        if (maxPlayers >= 4 && CoopGameConfig.Slots[3].IsActiveInGame && !Player2DeathState.IsPendingRevive(3))

        {

            Vector3 p4Pos = p1.transform.position + new Vector3(forward * (spacing * 3f), 0f, 0f);

            Player4 = SpawnGuestIfNeeded(Player4, p1, 3, p4Pos, p1Orientation);

        }



        IgnoreCollisionsBetweenAllPlayers();



        // Registrar P1 en CoopPlayerRegistry y asignar etiqueta

        CoopPlayerRegistry.RegisterInstance(0, p1);

        AddNameLabel(p1, CoopPlayerRegistry.GetDisplayName(0), CoopPlayerRegistry.GetLabelColor(0), outlineColor: CoopPlayerRegistry.GetOutlineColor(0));



        // Registrar targets en la camara

        if (CameraManager.Instance != null && CameraManager.Instance.ProCamera2D != null)

        {

            CameraManager_UpdateNewCameraParams_Patch.AddPlayer2AsCameraTarget(CameraManager.Instance.ProCamera2D);

        }



        // HUD Cooperativo
        int connectedCount = CoopGameConfig.GetActiveConnectedPlayerCount();
        RebuildCoopHud();

        Combat.CoopEnemyScaling.SetDefaultsForPlayerCount(connectedCount);
    }

    private static Vector3 GetSafeGuestArrivalPosition(Penitent p1, int slot, Tools.Level.Interactables.Door[] autoEnterDoors)
    {
        Vector3 p1Pos = p1.transform.position;
        float forward = (p1.Status != null && p1.Status.Orientation == EntityOrientation.Left) ? -1f : 1f;
        Vector3 candidate = p1Pos + new Vector3(forward * (0.35f * slot), 0f, 0f);

        bool overlapsAutoDoor = InteractableSensors.IsPointInAnyDoorSensor(autoEnterDoors, candidate);
        if (!overlapsAutoDoor && HasSolidGroundBelow(candidate) && !HasSolidWallBetween(p1Pos, candidate))
        {
            return candidate;
        }

        return new Vector3(p1Pos.x, p1Pos.y, p1Pos.z);
    }

    private static bool HasSolidGroundBelow(Vector3 pos)
    {
        Vector2 origin = new Vector2(pos.x, pos.y + 0.5f);
        RaycastHit2D[] hits = Physics2D.RaycastAll(origin, Vector2.down, 2.0f);
        for (int i = 0; i < hits.Length; i++)
        {
            Collider2D col = hits[i].collider;
            if (col == null || col.isTrigger) continue;
            if (col.GetComponentInParent<Penitent>() != null) continue;
            return true;
        }
        return false;
    }

    private static bool HasSolidWallBetween(Vector3 from, Vector3 to)
    {
        Vector2 a = new Vector2(from.x, from.y + 0.5f);
        Vector2 b = new Vector2(to.x, to.y + 0.5f);
        Vector2 delta = b - a;
        float dist = delta.magnitude;
        if (dist <= 0.01f) return false;

        RaycastHit2D[] hits = Physics2D.RaycastAll(a, delta / dist, dist);
        for (int i = 0; i < hits.Length; i++)
        {
            Collider2D col = hits[i].collider;
            if (col == null || col.isTrigger) continue;
            if (col.GetComponentInParent<Penitent>() != null) continue;
            return true;
        }
        return false;
    }

    internal static void RebuildCoopHud()
    {
        foreach (CoopPlayerContext ctx in CoopPlayers.All) ctx.DestroyHud();
        CoopPurgeHUD.DestroyAll();

        // Health and fervour bars are built for every present guest in both layouts (not only P2).
        if (!CoopGameConfig.IsHudLayout3Plus)
        {
            Player2HudFadeSync.RestoreVanillaRightPartIn2P();
            foreach (CoopPlayerContext ctx in CoopPlayers.ActiveGuests) ctx.EnsureGuestBars();
            CoopPlayerContext purgeGuest = Player2 != null ? CoopPlayers.Get(1) : null;
            if (purgeGuest == null || purgeGuest.Penitent == null)
            {
                foreach (CoopPlayerContext ctx in CoopPlayers.ActiveGuests)
                {
                    if (ctx.Penitent != null) { purgeGuest = ctx; break; }
                }
            }
            if (purgeGuest != null && purgeGuest.Penitent != null)
            {
                Player2PurgePoints.DataSlot = purgeGuest.Index;
                Player2PurgePoints.EnsureCreated(purgeGuest.Penitent);
            }
            else
            {
                Player2PurgePoints.SetVisible(false, instant: true);
            }
        }
        else
        {
            if (Player2PurgePoints.CloneRect != null)
            {
                Player2PurgePoints.SetVisible(false, instant: true);
            }
            foreach (CoopPlayerContext ctx in CoopPlayers.ActiveGuests) ctx.EnsureGuestBars();
            try
            {
                CoopPurgeHUD.EnsureCreatedAll();
            }
            catch (System.Exception ex)
            {
                if (Main.CoopLocal != null)
                {
                    Blasphemous.ModdingAPI.ModLog.Error($"[CoopLocal] Error creating Purge HUD: {ex}", Main.CoopLocal);
                }
            }
        }

        CoopFervourBars.BringToFrontAll();
        CoopHealthBars.BringToFrontAll();
        Player2HudFadeSync.ApplyCurrentFadeState();
        HudLayoutDebugEditor.EnsureCreated();
    }



    public static void SpawnGuestPlayerDynamically(int slotIndex)

    {

        if (slotIndex < 1 || slotIndex > 3) return;

        if (Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineClient) return;

        if (GetPlayer(slotIndex) != null) return;



        Penitent p1 = Core.Logic != null ? Core.Logic.Penitent : null;

        if (p1 == null) return;



        EntityOrientation p1Orientation = p1.Status != null ? p1.Status.Orientation : EntityOrientation.Right;

        float forward = (p1Orientation == EntityOrientation.Left) ? -1.0f : 1.0f;

        Vector3 spawnPos = p1.transform.position + new Vector3(forward * (0.8f * slotIndex), 0f, 0f);



        Penitent guest = SpawnSingleGuestPlayer(p1, slotIndex, spawnPos, p1Orientation);

        SetPlayer(slotIndex, guest);

        CoopGameConfig.Slots[slotIndex].IsOnlineConnected = true;



        IgnoreCollisionsBetweenAllPlayers();



        if (CameraManager.Instance != null && CameraManager.Instance.ProCamera2D != null)

        {

            CameraManager_UpdateNewCameraParams_Patch.AddPlayer2AsCameraTarget(CameraManager.Instance.ProCamera2D);

        }



        int connectedCount = CoopGameConfig.GetActiveConnectedPlayerCount();
        RebuildCoopHud();

        Combat.CoopEnemyScaling.SetDefaultsForPlayerCount(connectedCount);



        string pName = CoopPlayerRegistry.GetDisplayName(slotIndex);

        Player2InventoryManager.SyncAllVanillaInventoryToCoopPlayers();
        Core.Audio?.PlayOneShot("event:/SFX/UI/EquipItem");

        if (Gameplay.UI.UIController.instance != null)

        {

            Gameplay.UI.UIController.instance.ShowPopUp($"¡{pName} se ha unido!", string.Empty, 2.5f, blockPlayer: false);

        }



        if (Main.CoopLocal != null)

        {

            Blasphemous.ModdingAPI.ModLog.Info($"[CoopHotPlug] P{slotIndex + 1} ({pName}) se ha unido dinámicamente. Jugadores activos: {connectedCount}", Main.CoopLocal);

        }

    }



    public static void DespawnGuestPlayerDynamically(int slotIndex)

    {

        if (slotIndex < 1 || slotIndex > 3) return;

        Penitent guest = GetPlayer(slotIndex);

        if (guest == null) return;



        string pName = CoopPlayerRegistry.GetDisplayName(slotIndex);



        Player2SkillManager.Persist();

        Player2InventoryManager.Persist();

        if (!guest.Status.Dead)

        {

            Player2StatsSync.SaveCurrentVitals(guest, slotIndex);

        }



        if (CameraManager.Instance != null && CameraManager.Instance.ProCamera2D != null)

        {

            CameraManager.Instance.ProCamera2D.RemoveCameraTarget(guest.transform);

        }



        CoopPlayers.Get(slotIndex)?.DestroyHud();



        CoopPlayerRegistry.UnregisterInstance(slotIndex);

        SetPlayer(slotIndex, null);

        CoopGameConfig.Slots[slotIndex].IsOnlineConnected = false;

        Object.Destroy(guest.gameObject);



        int connectedCount = CoopGameConfig.GetActiveConnectedPlayerCount();

        Combat.CoopEnemyScaling.SetDefaultsForPlayerCount(connectedCount);

        RebuildCoopHud();



        Core.Audio?.PlayOneShot("event:/SFX/UI/UnequipItem");

        if (Gameplay.UI.UIController.instance != null)

        {

            Gameplay.UI.UIController.instance.ShowPopUp($"¡{pName} se ha desconectado!", string.Empty, 2.5f, blockPlayer: false);

        }



        if (Main.CoopLocal != null)

        {

            Blasphemous.ModdingAPI.ModLog.Info($"[CoopHotPlug] P{slotIndex + 1} ({pName}) se ha desconectado dinámicamente. Jugadores activos: {connectedCount}", Main.CoopLocal);

        }

    }



    public static void ToggleGuestPlayerDynamically(int slotIndex)

    {

        if (GetPlayer(slotIndex) == null)

        {

            SpawnGuestPlayerDynamically(slotIndex);

        }

        else

        {

            DespawnGuestPlayerDynamically(slotIndex);

        }

    }



    // SpawnAllGuestPlayers tambien se llama al revivir en un Prie-Dieu, cuando los invitados VIVOS ya existen: antes se
    // instanciaba otro Penitent encima de cada uno y el anterior quedaba huerfano (sin registrar, movido por el input de P1:
    // el "clon" de P4). Ahora un invitado vivo se conserva; uno muerto/destruido se limpia antes de crear el nuevo.
    private static Penitent SpawnGuestIfNeeded(Penitent existing, Penitent p1, int slotIndex, Vector3 pos, EntityOrientation orientation)
    {
        if (existing != null)
        {
            if (existing.Status != null && !existing.Status.Dead) return existing;
            CleanupSinglePlayer(existing, slotIndex);
        }
        return SpawnSingleGuestPlayer(p1, slotIndex, pos, orientation);
    }

    private static Penitent SpawnSingleGuestPlayer(Penitent p1, int slotIndex, Vector3 spawnPosition, EntityOrientation orientation = EntityOrientation.Right)

    {

        Penitent pPrefab = Resources.Load<Penitent>("Core/Penitent");

        Penitent guest = Object.Instantiate(pPrefab, spawnPosition, Quaternion.identity);

        Object.DontDestroyOnLoad(guest.gameObject);

        CopyLayersRecursively(p1.transform, guest.transform);

        guest.SetOrientation(orientation);

        guest.PlatformCharacterController.PlatformCharacterPhysics.GravityScale = 3f;



        CoopSaveManager.EnsureLoadedForCurrentSlot();

        CoopSaveManager.ApplyConfigToGame(CoopSaveManager.CurrentSave);

        // Primer ingreso online: copiar la progresion del anfitrion ANTES de EnsureSynced (aplica el baseline) y de las
        // recargas de Player2SkillManager/Player2InventoryManager (releen del disco; por eso se guarda dentro de CopyFromHost).
        // Solo se consume si CopyFromHost tuvo exito; un respawn posterior no lo vuelve a copiar.
        bool freshCopied = false;
        int freshSaveSlot = -1;
        if (Player2ProgressionSync.HasPendingFreshJoin(slotIndex) && CoopSettings.CopyHostProgressionOnJoin)
        {
            freshSaveSlot = CoopSaveManager.CurrentSlot >= 0 ? CoopSaveManager.CurrentSlot : PersistentManager.GetAutomaticSlot();
            freshCopied = Player2ProgressionSync.CopyFromHost(slotIndex, p1, freshSaveSlot);
            if (freshCopied) Player2ProgressionSync.TakePendingFreshJoin(slotIndex);
        }

        Player2StatsSync.EnsureSynced(p1, guest, slotIndex);
        if (freshCopied) Player2ProgressionSync.ReconcileAfterApply(slotIndex, p1, guest, freshSaveSlot);

        Player2SkillManager.EnsureLoadedForCurrentSlot();

        Player2InventoryManager.EnsureLoadedForCurrentSlot();



        CoopPlayerRegistry.RegisterInstance(slotIndex, guest);

        AddNameLabel(guest, CoopPlayerRegistry.GetDisplayName(slotIndex), CoopPlayerRegistry.GetLabelColor(slotIndex), outlineColor: CoopPlayerRegistry.GetOutlineColor(slotIndex));



        // Aplicar aspecto / skin configurado

        string skinId = CoopGameConfig.Slots[slotIndex].SkinId;

        if (string.IsNullOrEmpty(skinId)) skinId = CoopPlayerRegistry.GetSlot(slotIndex).SkinPaletteId;

        var swapper = guest.GetComponentInChildren<Gameplay.GameControllers.Effects.Player.Recolor.ColorPaletteSwapper>();

        if (swapper != null && !string.IsNullOrEmpty(skinId))

        {

            ColorPaletteSwapper_ForcePlayer2TrueApostasy_Patch.ApplySkinToSwapper(swapper, skinId);

        }



        MudAreaEffect_OnExitAreaEffect_Patch.RememberBaseline(guest);

        if (MultiPlayer.CoopNetworkManager.IsOnlineHost && CoopGameConfig.Slots[slotIndex].Device == CoopDeviceType.RemoteSteam)
        {
            MultiPlayer.CoopNetworkManager.SendProgressionForSlot(slotIndex);
        }



        if (Main.CoopLocal != null)

        {

            Blasphemous.ModdingAPI.ModLog.Info(

                $"Guest P{slotIndex + 1} spawned at {spawnPosition} (p1 at {p1.transform.position})",

                Main.CoopLocal);

        }



        return guest;

    }



    // Round 54: replaces the old SetLayerRecursively(Transform, int) - a single layer value

    // stamped onto every node - with a per-node copy from P1's own live hierarchy onto P2's,

    // matched by child index (both are instances of the same "Core/Penitent" prefab structure, so

    // child order is stable between them). This is what actually makes P2's per-child layers

    // (Attack Area, #Abilities, etc.) match P1's real ones instead of collapsing them all onto

    // whatever the root happens to be - see the comments on OnLevelLoaded/OnPlayerSpawn above for

    // the concrete bug this fixes. Defensively caps at the shorter of the two child counts in case

    // the two hierarchies ever briefly diverge (shouldn't happen for two instances of the same

    // prefab, but costs nothing to guard against).

    private static void CopyLayersRecursively(Transform source, Transform target)

    {

        target.gameObject.layer = source.gameObject.layer;

        int childCount = Mathf.Min(source.childCount, target.childCount);

        for (int i = 0; i < childCount; i++)

        {

            CopyLayersRecursively(source.GetChild(i), target.GetChild(i));

        }

    }



    private const string NameLabelChildName = "CoopLocalNameLabel";



    private static void AddNameLabel(Penitent penitent, string label, Color32 color, Color? outlineColor = null)

    {

        if (penitent == null) return;

        AddNameLabel(penitent.transform, label, color, outlineColor);

    }



    /// <summary>
    /// Creates the floating name label (game TMP font, fixed world height, outline ring, "Player" sorting) under
    /// <paramref name="parent"/>. Shared by real Penitents and the online client's puppets so both look identical.
    /// Returns the label root (existing one if already present).
    /// </summary>
    internal static Transform AddNameLabel(Transform parent, string label, Color32 color, Color? outlineColor = null)

    {

        if (parent == null) return null;

        Transform existing = parent.Find(NameLabelChildName);

        if (existing != null)

        {

            return existing;

        }



        GameObject labelObject = new GameObject(NameLabelChildName);

        labelObject.transform.SetParent(parent, worldPositionStays: false);

        labelObject.transform.localPosition = new Vector3(0f, 2.3f, 0f);

        // Keep the label upright even if the parent gets horizontally flipped for orientation.

        labelObject.AddComponent<KeepLocalTransform>();



        if (outlineColor.HasValue)

        {

            // No outline: faked with 8 duplicate copies of the same text, offset by a tiny

            // amount in a ring around the real text and drawn one sorting order behind it.

            // Classic "poor man's outline" trick - kept as-is so the new TMP labels look

            // identical to the old legacy ones, just with the game's actual font.

            const float offset = 0.045f;

            Vector3[] outlineOffsets =

            {

                new Vector3(-offset, 0f, 0f), new Vector3(offset, 0f, 0f),

                new Vector3(0f, -offset, 0f), new Vector3(0f, offset, 0f),

                //new Vector3(-offset, -offset, 0f), new Vector3(-offset, offset, 0f),

                //new Vector3(offset, -offset, 0f), new Vector3(offset, offset, 0f),

            };

            foreach (Vector3 delta in outlineOffsets)

            {

                GameObject outlineObject = new GameObject(NameLabelChildName + "_Outline");

                outlineObject.transform.SetParent(labelObject.transform, worldPositionStays: false);

                outlineObject.transform.localPosition = delta;

                CreateLabelTextMesh(outlineObject, label, outlineColor.Value, sortingOrder: 99);

            }

        }



        CreateLabelTextMesh(labelObject, label, color, sortingOrder: 100);

        return labelObject.transform;

    }



    internal static void UpdateNameLabel(Penitent penitent, string label, Color32 color, Color? outlineColor = null)

    {

        if (penitent == null) return;

        UpdateNameLabel(penitent.transform, label, color, outlineColor);

    }



    /// <summary>
    /// Re-applies a slot's configured name/color/skin (CoopGameConfig.Slots) to the registry and, if the guest is already
    /// spawned, to its name label and palette swapper. Used when an online guest sends or changes its cosmetics.
    /// </summary>
    internal static void RefreshGuestCosmetics(int slotIndex)

    {

        CoopGameConfig.ApplyToRegistry();

        if (slotIndex < 1 || slotIndex > 3) return;

        Penitent guest = GetPlayer(slotIndex);

        if (guest == null) return;

        UpdateNameLabel(guest, CoopPlayerRegistry.GetDisplayName(slotIndex), CoopPlayerRegistry.GetLabelColor(slotIndex), outlineColor: CoopPlayerRegistry.GetOutlineColor(slotIndex));

    }



    /// <summary>Removes the floating name label from <paramref name="parent"/>, if any.</summary>
    internal static void RemoveNameLabel(Transform parent)

    {

        if (parent == null) return;

        Transform labelTr = parent.Find(NameLabelChildName);

        if (labelTr != null) Object.Destroy(labelTr.gameObject);

    }



    internal static void UpdateNameLabel(Transform parent, string label, Color32 color, Color? outlineColor = null)

    {

        if (parent == null) return;

        Transform labelTr = parent.Find(NameLabelChildName);

        if (labelTr == null)

        {

            AddNameLabel(parent, label, color, outlineColor);

            return;

        }



        var texts = labelTr.GetComponentsInChildren<TMPro.TextMeshPro>(includeInactive: true);

        foreach (var tm in texts)

        {

            tm.text = label;

            if (tm.gameObject.name.Contains("Outline"))

            {

                if (outlineColor.HasValue) tm.color = outlineColor.Value;

            }

            else

            {

                tm.color = color;

            }

        }

    }



    // The game's real Latin TMP font (the same one the in-game UI text uses; asset name captured

    // in the Round-50 journal note). It is a serialized runtime asset - not loadable by path - so

    // it can only be found by scanning the loaded resources once and reusing it for all labels.

    private const string GameFontName = "MajesticExtended_FullLatin";

    private static TMPro.TMP_FontAsset gameFont;



    // Target world-space height of the label text. The legacy TextMesh label it replaces rendered

    // about this tall. TMP fontSize is in font units, not world units - so we build a mesh at a

    // base size, measure its real world height, then rescale fontSize so the text lands at

    // LabelTargetHeight. The rect stays at localScale (1,1,1), so KeepLocalTransform and the

    // outline offset ring stay exactly as before.

    private const float LabelTargetHeight = 0.4f;

    private const float LabelBaseFontSize = 5f;



    private static void CreateLabelTextMesh(GameObject target, string label, Color32 color, int sortingOrder)

    {

        // Adding a RectTransform upgrades the object's existing Transform in place, which can

        // reset its localPosition - re-apply it afterwards so the label stays above the penitent.

        Vector3 localPosition = target.transform.localPosition;



        // TMPro.TextMeshPro extends TMP_Text: TMP_Text lazily grabs a RectTransform and

        // LoadDefaultSettings writes m_rectTransform.sizeDelta, so a RectTransform must exist on

        // the object before the component is added (same pattern as Player2ModeIndicator).

        if (target.GetComponent<RectTransform>() == null)

        {

            target.AddComponent<RectTransform>();

        }

        target.transform.localPosition = localPosition;



        TMPro.TextMeshPro textMesh = target.AddComponent<TMPro.TextMeshPro>();

        textMesh.text = label;

        textMesh.color = color;

        textMesh.alignment = TMPro.TextAlignmentOptions.Center;

        textMesh.enableAutoSizing = false;

        textMesh.fontSize = LabelBaseFontSize;



        if (gameFont == null)

        {

            gameFont = System.Array.Find(Resources.FindObjectsOfTypeAll<TMPro.TMP_FontAsset>(),

                f => f != null && f.name == GameFontName);

        }



        if (gameFont != null)

        {

            textMesh.font = gameFont;

        }



        // Build at the base fontSize, measure the rendered mesh's real height, then rescale the

        // fontSize so the label lands at the same world height the old legacy label had.

        textMesh.ForceMeshUpdate();

        MeshFilter meshFilter = target.GetComponent<MeshFilter>();

        if (meshFilter != null)

        {

            float measuredHeight = meshFilter.mesh.bounds.size.y;

            if (measuredHeight > 0.001f)

            {

                textMesh.fontSize = LabelBaseFontSize * (LabelTargetHeight / measuredHeight);

                textMesh.ForceMeshUpdate();

            }

        }



        MeshRenderer meshRenderer = target.GetComponent<MeshRenderer>();

        if (meshRenderer != null)

        {

            meshRenderer.sortingLayerName = "Player";

            meshRenderer.sortingOrder = sortingOrder;

        }

    }

}



// Penitent's sprite flip is done via SpriteRenderer.flipX (not a transform scale flip), so a

// plain child object wouldn't normally need this - but Penitent.SetOrientation can also flip

// the renderer via a scale change in some code paths, so this keeps the label's own local

// scale pinned to (1,1,1) every frame regardless of what the parent does.
