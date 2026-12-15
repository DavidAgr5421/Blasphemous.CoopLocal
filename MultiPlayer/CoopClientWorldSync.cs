using System;
using System.Collections.Generic;
using Com.LuisPedroFonseca.ProCamera2D;
using Framework.Managers;
using Gameplay.GameControllers.Camera;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Penitent;
using UnityEngine;
using UnityEngine.UI;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Sincronizador visual del mundo para el Cliente en modo cooperativo en línea.
/// Recibe los paquetes WorldState del Anfitrión y actualiza las posiciones, animaciones,
/// orientación y vitals de todos los penitentes en pantalla, además de enfocar la cámara local.
/// </summary>
public class CoopClientWorldSync : MonoBehaviour
{
    private static CoopClientWorldSync _instance;
    public static CoopClientWorldSync Instance
    {
        get
        {
            if (_instance == null)
            {
                Initialize();
            }
            return _instance;
        }
    }

    public class PlayerPuppet
    {
        public int SlotIndex;
        public GameObject Root;
        public SpriteRenderer Renderer;
        public Animator Anim;
        /// <summary>Root of the floating name label (same TMP label the host draws, see CoopLocal.AddNameLabel).</summary>
        public Transform NameLabel;
        /// <summary>Buffered host snapshots of this player; Update draws Root at the delayed render time.</summary>
        public readonly SnapshotInterpolator Interp = new SnapshotInterpolator();
        public bool StarvedLastFrame; // NetDiag: counts one underrun per starvation episode
        public int LastAnimHash;
        public bool GateDiagLogged;
        public string AppliedSkin = "";
        public float NextDiagStateLog; // [PuppetDiag-state] throttle (solo logs)
        public bool IsDead;
        public bool HiddenByKneel; // oculto mientras un clon de la animación del prie-dieu lo sustituye
        public float LastStateTime; // unscaled time of the last WorldState entry for this slot
        public Vector2 RawPos; // newest host position for this slot, not delayed by the interpolator (room entry placement)
        public float RawPosTime = -1f; // unscaled time RawPos was received
        public ushort RawPosSceneHash;
    }

    private readonly Dictionary<int, PlayerPuppet> puppets = new Dictionary<int, PlayerPuppet>();

    /// <summary>Adaptive render delay behind the receive clock (host broadcasts at 30 Hz).</summary>
    private static readonly AdaptiveInterpDelay playerInterpDelay = new AdaptiveInterpDelay(0.055f, 0.18f, 0.10f, 1f / 30f);
    internal static float CurrentPlayerInterpDelay => playerInterpDelay.CurrentDelay;
    /// <summary>Drops WorldState packets that arrive out of order or duplicated (reset with the puppets).</summary>
    private readonly SequenceFilter worldSequence = new SequenceFilter();

    // Animators de títeres: PuppetBehaviourGate salta los StateMachineBehaviour vanilla sobre ellos.
    private static readonly HashSet<int> puppetAnimatorIds = new HashSet<int>();
    internal static bool IsPuppetAnimator(Animator a) => a != null && puppetAnimatorIds.Contains(a.GetInstanceID());
    private ProCamera2D proCamera;

    public static void Initialize()
    {
        if (_instance != null) return;

        GameObject go = new GameObject("CoopClientWorldSync");
        UnityEngine.Object.DontDestroyOnLoad(go);
        _instance = go.AddComponent<CoopClientWorldSync>();
    }

    private void Awake()
    {
        _instance = this;
    }

    private void Update()
    {
        if (!CoopNetworkManager.IsOnlineClient) return;

        // Vanilla re-habilita el SpriteRenderer del penitente local tras cambios de escena;
        // mientras existan títeres, mantenerlo oculto para evitar el duplicado fantasma
        // (con ClientSideMovement el Penitente local es el jugador principal: se muestra y no se oculta)
        if (puppets.Count > 0 && !CoopClientMovement.ClientActive)
        {
            Penitent localPenitent = Core.Logic?.Penitent;
            if (localPenitent != null && localPenitent.SpriteRenderer != null)
            {
                localPenitent.SpriteRenderer.enabled = false;
            }
            Player2ProgressionSync.ReapplyClientProgressionIfPending(localPenitent);
        }

        if (Time.unscaledTime >= nextPrieRetry)
        {
            nextPrieRetry = Time.unscaledTime + 1f;
            CoopOnlineSync.TryApplyPendingPrieDieus();
            long sceneStart = System.Diagnostics.Stopwatch.GetTimestamp();
            CoopSceneStateSync.TryApply();
            CoopNetDiag.OnSceneTick("CoopSceneStateSync.pending", CoopNetworkManager.TicksToMs(System.Diagnostics.Stopwatch.GetTimestamp() - sceneStart));
        }

        CoopClientInteractPrompts.Tick();

        // Draw each puppet at the delayed render time, interpolated between the buffered host snapshots
        double renderTime = Time.unscaledTime - playerInterpDelay.CurrentDelay;
        foreach (var puppet in puppets.Values)
        {
            if (puppet.Root != null)
            {
                // With client-side movement the main player's own puppet is hidden: its local Penitent is drawn instead.
                if (puppet.HiddenByKneel || CoopClientMovement.IsClientOwned(puppet.SlotIndex)) ApplyKneelHidden(puppet, true);
                bool starved = puppet.Interp.IsStarved(renderTime, CoopNetDiag.PlayerStarveGap);
                if (starved && !puppet.StarvedLastFrame) CoopNetDiag.OnPlayerUnderrun();
                puppet.StarvedLastFrame = starved;
                if (puppet.Interp.Sample(renderTime, out float x, out float y))
                {
                    Transform t = puppet.Root.transform;
                    t.position = new Vector3(x, y, t.position.z);
                }
            }
        }
    }

    /// <summary>
    /// The online client's own vanilla Penitent stays alive (hidden) and keeps reacting to this PC's input, so its vanilla
    /// effects (dash dust, ghost trail, attack slashes) are the only ones the client sees for its own player. Pin it to the
    /// visible puppet of this PC's main slot so those effects play where the player actually is, instead of at the
    /// hidden Penitent's own unsynced position. Runs after Update so effects spawned next frame start at the puppet.
    /// </summary>
    private const float AlignDelayAfterSpawn = 1f;
    private const float AlignMaxStateAge = 0.5f;
    private int alignedPenitentId;
    private float alignAllowedAt;

    private void LateUpdate()
    {
        if (!CoopNetworkManager.IsOnlineClient || puppets.Count == 0) return;
        if (CoopClientMovement.ClientActive) return; // the local Penitent owns its position (CoopClientMovement)
        if (!puppets.TryGetValue(CoopNetworkManager.LocalAssignedSlot, out PlayerPuppet mine)) return;
        if (mine.Root == null || mine.IsDead || mine.HiddenByKneel) return;

        Penitent local = Core.Logic?.Penitent;
        if (local == null) return;

        // A new local Penitent appears on every level load while puppets still hold the previous scene's positions:
        // wait a moment and only follow fresh host state, so the hidden Penitent is never dropped at stale coordinates.
        int id = local.GetInstanceID();
        if (id != alignedPenitentId)
        {
            alignedPenitentId = id;
            alignAllowedAt = Time.unscaledTime + AlignDelayAfterSpawn;
            return;
        }
        if (Time.unscaledTime < alignAllowedAt || Time.unscaledTime - mine.LastStateTime > AlignMaxStateAge) return;

        Vector3 target = mine.Root.transform.position;
        Vector3 current = local.transform.position;
        if (Mathf.Abs(current.x - target.x) < 0.001f && Mathf.Abs(current.y - target.y) < 0.001f) return;
        local.transform.position = new Vector3(target.x, target.y, current.z);
    }

    /// <summary>
    /// Aplica el estado del mundo recibido del Anfitrión.
    /// </summary>
    public void ApplyWorldState(WorldStateData state)
    {
        if (state == null || state.Players == null) return;
        if (!worldSequence.Accept(state.Sequence)) return; // out-of-order / duplicate unreliable packet

        CameraTargetDebugToggle.Apply();
        double now = Time.unscaledTime;
        ushort localSceneHash = EnemySyncRegistry.SceneHash16();
        bool staleScene = state.SceneHash != 0 && localSceneHash != 0 && state.SceneHash != localSceneHash;
        if (!staleScene) playerInterpDelay.Observe(now);

        for (int i = 0; i < state.Players.Length; i++)
        {
            try
            {
                var p = state.Players[i];
                ClientVitals.Set(p);
                PlayerPuppet puppet = GetOrCreatePuppet(p.SlotIndex);
                if (puppet == null || puppet.Root == null) continue;

                // 1. Snapshot for the interpolator (drawn in Update). Skip coordinates from a different scene.
                if (!staleScene)
                {
                    puppet.Interp.Add(now, p.PosX, p.PosY, p.VelX, p.VelY);
                    puppet.LastStateTime = (float)now;
                    puppet.RawPos = new Vector2(p.PosX, p.PosY);
                    puppet.RawPosTime = (float)now;
                    puppet.RawPosSceneHash = state.SceneHash;
                }

                puppet.IsDead = p.IsDead;

                // 2. Orientación (Facing direction)
                if (puppet.Renderer != null)
                {
                    puppet.Renderer.flipX = !p.FacingRight;
                }

                // 3. Animación
                // Bools del animator cada paquete; el estado se fuerza al cambiar o si el títere se desvió.
                if (puppet.Anim != null && puppet.Anim.runtimeAnimatorController != null)
                {
                    if (!puppet.GateDiagLogged)
                    {
                        puppet.GateDiagLogged = true;
                        PuppetBehaviourGate.LogUncovered(puppet.Anim, p.SlotIndex);
                    }
                    CoopAnimationStates.WriteBools(puppet.Anim, p.AnimBools);
                    int hash = p.AnimStateHash;
                    if (hash != 0)
                    {
                        bool changed = hash != puppet.LastAnimHash;
                        bool drifted = puppet.Anim.GetCurrentAnimatorStateInfo(0).fullPathHash != hash && !puppet.Anim.IsInTransition(0);
                        if ((changed || drifted) && puppet.Anim.HasState(0, hash))
                        {
                            puppet.Anim.Play(hash, 0, changed ? p.AnimNormTime / 255f : float.NegativeInfinity);
                        }
                        puppet.LastAnimHash = hash;
                    }
                }

                // 4. Si este slot corresponde al jugador local del cliente, actualizar HUD principal
                if (p.SlotIndex == CoopNetworkManager.LocalAssignedSlot)
                {
                    CoopClientMovement.ClientSetOwnDead(p.IsDead && CoopClientMovement.ClientActive);
                    UpdateClientLocalVitals(p);
                }

                // [PuppetDiag-state] cada 2s por títere: clip que su Animator reproduce realmente (solo logs)
                if (puppet.Anim != null && Time.unscaledTime >= puppet.NextDiagStateLog)
                {
                    puppet.NextDiagStateLog = Time.unscaledTime + 2f;
                    DashParryDebugLog.LogVerbose($"[PuppetDiag-state] P{p.SlotIndex + 1} anim.fullPathHash={puppet.Anim.GetCurrentAnimatorStateInfo(0).fullPathHash} host={p.AnimStateHash} bools=0x{p.AnimBools:X}");
                }
            }
            catch (Exception e)
            {
                SwallowedExceptions.Report(e, "puppet:apply");
            }
        }

        // HUD of the other players (health, fervour, tears): built once per slot that has vitals (HUD/ClientRemoteHud.cs).
        ClientRemoteHud.EnsureBars(Core.Logic?.Penitent);
    }

    private float nextPrieRetry;

    /// <summary>Transform raíz del títere de un puesto (null si aún no existe).</summary>
    public Transform TryGetPuppetTransform(int slot)
    {
        return puppets.TryGetValue(slot, out PlayerPuppet p) && p.Root != null ? p.Root.transform : null;
    }

    /// <summary>Diagnostics (CoopNetDiag): sums and max of the snapshot buffer depth over the player puppets.</summary>
    internal void DiagBufferDepth(ref int sum, ref int n, ref int max)
    {
        foreach (PlayerPuppet p in puppets.Values)
        {
            int depth = p.Interp.Count;
            sum += depth;
            n++;
            if (depth > max) max = depth;
        }
    }

    /// <summary>Puppet of a slot (null if it does not exist yet). Used by the hit feedback (CoopHitEvents).</summary>
    internal PlayerPuppet TryGetPuppet(int slot)
    {
        return puppets.TryGetValue(slot, out PlayerPuppet p) && p.Root != null ? p : null;
    }

    /// <summary>Oculta / restaura el sprite y la etiqueta del títere mientras dura la animación de rezo del prie-dieu.</summary>
    public void SetKneelHidden(int slot, bool hidden)
    {
        if (!puppets.TryGetValue(slot, out PlayerPuppet p) || p.Root == null) return;
        p.HiddenByKneel = hidden;
        ApplyKneelHidden(p, hidden);
    }

    internal List<int> GetActiveSlotIndices()
    {
        var list = new List<int>();
        foreach (int slot in puppets.Keys)
        {
            if (!list.Contains(slot)) list.Add(slot);
        }
        int[] mine = CoopNetworkManager.LocalAssignedSlots;
        if (mine != null)
        {
            for (int i = 0; i < mine.Length; i++)
            {
                if (mine[i] >= 0 && mine[i] < 4 && !list.Contains(mine[i])) list.Add(mine[i]);
            }
        }
        return list;
    }

    internal int MaxActiveSlotPlusOne
    {
        get
        {
            int maxSlot = 0;
            foreach (int slot in puppets.Keys)
            {
                if (slot > maxSlot) maxSlot = slot;
            }
            int[] mine = CoopNetworkManager.LocalAssignedSlots;
            if (mine != null)
            {
                for (int i = 0; i < mine.Length; i++)
                {
                    if (mine[i] > maxSlot && mine[i] < 4) maxSlot = mine[i];
                }
            }
            return Mathf.Clamp(maxSlot + 1, 1, 4);
        }
    }

    private static void ApplyKneelHidden(PlayerPuppet p, bool hidden)
    {
        if (p.Renderer != null) p.Renderer.enabled = !hidden;
        if (p.NameLabel != null && p.NameLabel.gameObject.activeSelf == hidden) p.NameLabel.gameObject.SetActive(!hidden);
    }

    /// <summary>Reaplica nombre, color y skin de cada títere (llegó información nueva del anfitrión).</summary>
    public void RefreshPuppetCosmetics()
    {
        foreach (var puppet in puppets.Values) ApplyPuppetCosmetics(puppet);
    }

    private static void ApplyPuppetCosmetics(PlayerPuppet puppet)
    {
        if (puppet == null || puppet.Root == null) return;
        int slot = puppet.SlotIndex;
        if (slot < 0 || slot >= 4) return;
        var cfg = CoopGameConfig.Slots[slot];

        var pal = CoopGameConfig.Palette[Mathf.Clamp(cfg.ColorIndex, 0, CoopGameConfig.Palette.Length - 1)];
        string labelText = string.IsNullOrEmpty(cfg.Name) ? ("P" + (slot + 1)) : cfg.Name;
        if (puppet.NameLabel == null)
            puppet.NameLabel = CoopLocal.AddNameLabel(puppet.Root.transform, labelText, pal.Color, outlineColor: (Color)pal.Outline);
        else
            CoopLocal.UpdateNameLabel(puppet.NameLabel.parent, labelText, pal.Color, outlineColor: (Color)pal.Outline);

        string skin = cfg.SkinId ?? "";
        if (puppet.Renderer != null && skin.Length > 0 && skin != puppet.AppliedSkin && Core.ColorPaletteManager != null)
        {
            Sprite palette = Core.ColorPaletteManager.GetColorPaletteById(skin);
            if (palette != null && palette.texture != null)
            {
                puppet.Renderer.material.SetTexture("_PaletteTex", palette.texture);
                puppet.AppliedSkin = skin;
            }
        }
    }

    private PlayerPuppet GetOrCreatePuppet(int slotIndex)
    {
        if (puppets.TryGetValue(slotIndex, out PlayerPuppet puppet))
        {
            if (puppet.Root != null) return puppet;
            if (puppet.Anim != null) puppetAnimatorIds.Remove(puppet.Anim.GetInstanceID());
            puppets.Remove(slotIndex);
        }

        // Crear nuevo títere visual
        Penitent basePenitent = Core.Logic?.Penitent;
        if (basePenitent == null) return null;

        GameObject puppetGo = new GameObject($"ClientPuppet_P{slotIndex + 1}");
        UnityEngine.Object.DontDestroyOnLoad(puppetGo);

        SpriteRenderer sr = puppetGo.AddComponent<SpriteRenderer>();
        if (basePenitent.SpriteRenderer != null)
        {
            // Material propio por títere: si se compartiera el del Penitente local, todos tendrían la misma skin
            sr.material = new Material(basePenitent.SpriteRenderer.material);
            sr.sortingLayerName = basePenitent.SpriteRenderer.sortingLayerName;
            sr.sortingOrder = basePenitent.SpriteRenderer.sortingOrder + slotIndex;
        }

        Animator anim = puppetGo.AddComponent<Animator>();
        puppetAnimatorIds.Add(anim.GetInstanceID());
        if (basePenitent.Animator != null)
        {
            anim.runtimeAnimatorController = basePenitent.Animator.runtimeAnimatorController;
        }

        // The floating name label is created by ApplyPuppetCosmetics (shared with the host's guest labels).
        puppet = new PlayerPuppet
        {
            SlotIndex = slotIndex,
            Root = puppetGo,
            Renderer = sr,
            Anim = anim
        };

        Vector3 start = basePenitent.transform.position;
        puppetGo.transform.position = start;
        puppet.Interp.Add(Time.unscaledTime, start.x, start.y);
        puppets[slotIndex] = puppet;

        ApplyPuppetCosmetics(puppet);

        // [PuppetDiag] una vez por títere creado: estado de render/animación/etiqueta (solo logs)
        {
            string ctrlName = anim.runtimeAnimatorController != null ? anim.runtimeAnimatorController.name : "null";
            string labelState = puppet.NameLabel != null ? puppet.NameLabel.gameObject.activeInHierarchy.ToString() : "none";
            Blasphemous.ModdingAPI.ModLog.Info(
                $"[PuppetDiag] P{slotIndex + 1}: root.activeInHierarchy={puppetGo.activeInHierarchy} root.position={puppetGo.transform.position} " +
                $"sr.enabled={sr.enabled} sr.sprite==null={sr.sprite == null} sr.sortingLayer={sr.sortingLayerName} sr.sortingOrder={sr.sortingOrder} " +
                $"anim.enabled={anim.enabled} anim.controller={ctrlName} nameLabel.active={labelState}",
                Main.CoopLocal);
        }

        // Ocultar el penitente local vanilla de fondo para evitar duplicados en el cliente
        if (basePenitent.SpriteRenderer != null && slotIndex == 0 && !CoopClientMovement.ClientActive)
        {
            basePenitent.SpriteRenderer.enabled = false;
        }

        return puppet;
    }

    /// <summary>
    /// Cámara del cliente online: sigue los títeres (no el Penitente local oculto). Modo Coop = todos los títeres vivos;
    /// modo de un solo puesto = ese títere (si vive). Se llama cada frame desde CameraTargetDebugToggle.Apply.
    /// </summary>
    internal void ApplyClientCameraTargets(CameraDebugTargetMode mode)
    {
        if (proCamera == null)
        {
            proCamera = CameraManager.Instance != null ? CameraManager.Instance.ProCamera2D : null;
            if (proCamera == null) proCamera = UnityEngine.Object.FindObjectOfType<ProCamera2D>();
        }
        if (proCamera == null) return;

        var wanted = new List<Transform>();
        int single = (int)mode;
        if (single >= 0 && puppets.TryGetValue(single, out PlayerPuppet sp) && sp.Root != null && !sp.IsDead)
        {
            wanted.Add(CameraTargetOf(sp));
        }
        else
        {
            foreach (var pp in puppets.Values)
            {
                if (pp.Root != null && !pp.IsDead) wanted.Add(CameraTargetOf(pp));
            }
        }
        if (wanted.Count == 0)
        {
            int[] mine = CoopNetworkManager.LocalAssignedSlots;
            for (int m = 0; m < mine.Length && wanted.Count == 0; m++)
            {
                if (puppets.TryGetValue(mine[m], out PlayerPuppet lp) && lp.Root != null) wanted.Add(CameraTargetOf(lp));
            }
        }
        if (wanted.Count == 0) return; // aún sin títeres: dejar la cámara vanilla

        if (proCamera.GetComponent<ProCamera2DZoomToFitTargets>() == null)
        {
            proCamera.gameObject.AddComponent<ProCamera2DZoomToFitTargets>();
        }

        bool changed = false;
        var toRemove = new List<Transform>();
        foreach (var t in proCamera.CameraTargets)
        {
            if (t.TargetTransform == null || !wanted.Contains(t.TargetTransform)) toRemove.Add(t.TargetTransform);
        }
        foreach (var t in toRemove)
        {
            if (t != null) proCamera.RemoveCameraTarget(t);
            changed = true;
        }
        if (toRemove.Count > 0) proCamera.CameraTargets.RemoveAll(x => x.TargetTransform == null);
        foreach (var t in wanted)
        {
            if (proCamera.GetCameraTarget(t) == null)
            {
                proCamera.AddCameraTarget(t, 1f, 1f, 0f, Vector2.zero);
                changed = true;
            }
        }
        if (changed) proCamera.Reset(centerOnTargets: true);
    }

    /// <summary>Camera target of a puppet: the local Penitent for this PC's main player with client-side movement, else the puppet.</summary>
    private static Transform CameraTargetOf(PlayerPuppet pp)
    {
        // During a level entry or kneel routine the local Penitent is hidden: keep camera on its puppet/clone position.
        if (CoopClientMovement.IsClientOwned(pp.SlotIndex) && !CoopClientMovement.EntryPending && !CoopClientMovement.KneelPending)
        {
            Penitent local = Core.Logic?.Penitent;
            if (local != null) return local.transform;
        }
        return pp.Root.transform;
    }

    private void UpdateClientLocalVitals(PlayerStateSync p)
    {
        try
        {
            Penitent penitent = Core.Logic?.Penitent;
            if (penitent != null && penitent.Stats != null)
            {
                if (penitent.Stats.Life != null)
                {
                    // Max first, so the displayed current value is clamped against the host's maximum, not the stale local one.
                    if (p.MaxHp > 0f && Mathf.Abs(penitent.Stats.Life.Final - p.MaxHp) > 0.5f)
                    {
                        penitent.Stats.Life.SetPermanentBonus(0f);
                        penitent.Stats.Life.MaxValue = p.MaxHp;
                    }
                    penitent.Stats.Life.Current = p.CurrentHp;
                }
                if (penitent.Stats.Fervour != null)
                {
                    if (p.MaxFervour > 0f && Mathf.Abs(penitent.Stats.Fervour.CurrentMax - p.MaxFervour) > 0.5f)
                    {
                        penitent.Stats.Fervour.SetPermanentBonus(0f);
                        penitent.Stats.Fervour.MaxValue = p.MaxFervour;
                    }
                    penitent.Stats.Fervour.Current = p.CurrentFervour;
                }
                if (penitent.Stats.Flask != null)
                {
                    penitent.Stats.Flask.Current = p.Flasks;
                }
                if (penitent.Stats.Purge != null)
                {
                    float clampedPurge = Mathf.Clamp(p.Purge, 0f, 9999999f);
                    int oldPurge = Mathf.FloorToInt(penitent.Stats.Purge.Current);
                    penitent.Stats.Purge.Current = clampedPurge;
                    if (oldPurge != Mathf.FloorToInt(clampedPurge) && Gameplay.UI.UIController.instance != null)
                    {
                        Gameplay.UI.UIController.instance.UpdatePurgePoints();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            DashParryDebugLog.LogOnce("CoopClientWorldSync.ApplyState", $"[CoopClientWorldSync] Error aplicando estado remoto: {ex.Message}", isWarning: true);
        }
    }

    public void ClearPuppets()
    {
        CoopClientPrieKneel.End();
        ProCamera2D cam = proCamera != null ? proCamera : (CameraManager.Instance != null ? CameraManager.Instance.ProCamera2D : null);
        foreach (var p in puppets.Values)
        {
            if (p.Root != null)
            {
                if (cam != null && cam.GetCameraTarget(p.Root.transform) != null) cam.RemoveCameraTarget(p.Root.transform);
                UnityEngine.Object.Destroy(p.Root);
            }
        }
        puppets.Clear();
        puppetAnimatorIds.Clear();
        worldSequence.Reset();
        playerInterpDelay.Reset();
        ClientRemoteHud.DestroyAll();
        ClientVitals.Clear();
        RestoreLocalPenitentVisibility();
    }

    /// <summary>
    /// Vuelve a mostrar el SpriteRenderer del penitente local (sin títeres que lo reemplacen).
    /// </summary>
    public void RestoreLocalPenitentVisibility()
    {
        Penitent localPenitent = Core.Logic?.Penitent;
        if (localPenitent != null && localPenitent.SpriteRenderer != null)
        {
            localPenitent.SpriteRenderer.enabled = true;
        }
    }
}

/// <summary>
/// Last vitals the host reported for each player slot (WorldState). On the online client these feed the HUD of the
/// players that are not local to this PC (HUD/ClientRemoteHud.cs, RemoteHudSource).
/// </summary>
internal static class ClientVitals
{
    public struct Entry
    {
        public float Hp;
        public float MaxHp;
        public float Fervour;
        public float MaxFervour;
        public int Purge;
        public byte Flasks;
        public bool IsDead;
        public bool HasData;
    }

    private static readonly Entry[] entries = new Entry[4];

    internal static void Set(PlayerStateSync p)
    {
        if (p.SlotIndex < 0 || p.SlotIndex >= entries.Length) return;
        entries[p.SlotIndex] = new Entry
        {
            Hp = p.CurrentHp,
            MaxHp = p.MaxHp,
            Fervour = p.CurrentFervour,
            MaxFervour = p.MaxFervour,
            Purge = p.Purge,
            Flasks = p.Flasks,
            IsDead = p.IsDead,
            HasData = true,
        };
    }

    internal static bool TryGet(int slot, out Entry entry)
    {
        if (slot >= 0 && slot < entries.Length && entries[slot].HasData)
        {
            entry = entries[slot];
            return true;
        }
        entry = default(Entry);
        return false;
    }

    internal static void Clear()
    {
        for (int i = 0; i < entries.Length; i++) entries[i] = default(Entry);
    }
}
