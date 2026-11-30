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
        public TextMesh NameTag;
        public Vector2 TargetPosition;
        public int LastAnimHash;
        public bool GateDiagLogged;
        public string AppliedSkin = "";
        public float NextDiagStateLog; // [PuppetDiag-state] throttle (solo logs)
        public bool IsDead;
        public bool HiddenByKneel; // oculto mientras un clon de la animación del prie-dieu lo sustituye
    }

    private readonly Dictionary<int, PlayerPuppet> puppets = new Dictionary<int, PlayerPuppet>();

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
        if (puppets.Count > 0)
        {
            Penitent localPenitent = Core.Logic?.Penitent;
            if (localPenitent != null && localPenitent.SpriteRenderer != null)
            {
                localPenitent.SpriteRenderer.enabled = false;
            }
        }

        if (Time.unscaledTime >= nextPrieRetry)
        {
            nextPrieRetry = Time.unscaledTime + 1f;
            CoopOnlineSync.TryApplyPendingPrieDieus();
            CoopSceneStateSync.TryApply();
        }

        CoopClientInteractPrompts.Tick();

        // Suavizar movimiento de los títeres visuales hacia sus posiciones objetivo
        foreach (var puppet in puppets.Values)
        {
            if (puppet.Root != null)
            {
                if (puppet.HiddenByKneel) ApplyKneelHidden(puppet, true);
                puppet.Root.transform.position = Vector2.Lerp(
                    puppet.Root.transform.position,
                    puppet.TargetPosition,
                    Time.deltaTime * 20f
                );
            }
        }
    }

    /// <summary>
    /// Aplica el estado del mundo recibido del Anfitrión.
    /// </summary>
    public void ApplyWorldState(WorldStateData state)
    {
        if (state == null || state.Players == null) return;

        CameraTargetDebugToggle.Apply();

        for (int i = 0; i < state.Players.Length; i++)
        {
            try
            {
                var p = state.Players[i];
                PlayerPuppet puppet = GetOrCreatePuppet(p.SlotIndex);
                if (puppet == null || puppet.Root == null) continue;

                // 1. Posición objetivo (interpolada en Update)
                puppet.TargetPosition = new Vector2(p.PosX, p.PosY);

                // Si está muy lejos (ej. teletransporte o cambio de zona), colocarlo directamente
                if (Vector2.Distance(puppet.Root.transform.position, puppet.TargetPosition) > 5f)
                {
                    puppet.Root.transform.position = puppet.TargetPosition;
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
    }

    private float nextPrieRetry;

    /// <summary>Transform raíz del títere de un puesto (null si aún no existe).</summary>
    public Transform TryGetPuppetTransform(int slot)
    {
        return puppets.TryGetValue(slot, out PlayerPuppet p) && p.Root != null ? p.Root.transform : null;
    }

    /// <summary>Oculta / restaura el sprite y la etiqueta del títere mientras dura la animación de rezo del prie-dieu.</summary>
    public void SetKneelHidden(int slot, bool hidden)
    {
        if (!puppets.TryGetValue(slot, out PlayerPuppet p) || p.Root == null) return;
        p.HiddenByKneel = hidden;
        ApplyKneelHidden(p, hidden);
    }

    private static void ApplyKneelHidden(PlayerPuppet p, bool hidden)
    {
        if (p.Renderer != null) p.Renderer.enabled = !hidden;
        if (p.NameTag != null)
        {
            MeshRenderer mr = p.NameTag.GetComponent<MeshRenderer>();
            if (mr != null) mr.enabled = !hidden;
        }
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

        if (puppet.NameTag != null)
        {
            puppet.NameTag.color = CoopGameConfig.Palette[Mathf.Clamp(cfg.ColorIndex, 0, CoopGameConfig.Palette.Length - 1)].Color;
            puppet.NameTag.text = string.IsNullOrEmpty(cfg.Name) ? ("P" + (slot + 1)) : cfg.Name;
        }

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

        // Etiqueta flotante con nombre
        GameObject tagGo = new GameObject("Nametag");
        tagGo.transform.SetParent(puppetGo.transform, false);
        tagGo.transform.localPosition = new Vector3(0f, 2.2f, 0f);

        TextMesh tm = tagGo.AddComponent<TextMesh>();
        tm.fontSize = 20;
        tm.characterSize = 0.08f;
        tm.anchor = TextAnchor.MiddleCenter;
        tm.alignment = TextAlignment.Center;
        tm.font = Font.CreateDynamicFontFromOSFont("Trajan Pro", 18);
        tm.color = CoopGameConfig.Palette[Mathf.Clamp(CoopGameConfig.Slots[slotIndex].ColorIndex, 0, CoopGameConfig.Palette.Length - 1)].Color;
        tm.text = CoopGameConfig.Slots[slotIndex].Name ?? $"P{slotIndex + 1}";

        MeshRenderer mr = tagGo.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            mr.sortingLayerName = "Overlay";
            mr.sortingOrder = 100;
        }

        puppet = new PlayerPuppet
        {
            SlotIndex = slotIndex,
            Root = puppetGo,
            Renderer = sr,
            Anim = anim,
            NameTag = tm,
            TargetPosition = basePenitent.transform.position
        };

        puppetGo.transform.position = basePenitent.transform.position;
        puppets[slotIndex] = puppet;

        // [PuppetDiag] una vez por títere creado: estado de render/animación/etiqueta (solo logs)
        {
            string ctrlName = anim.runtimeAnimatorController != null ? anim.runtimeAnimatorController.name : "null";
            string meshState = mr != null ? mr.enabled.ToString() : "no MeshRenderer";
            string fontName = tm.font != null ? tm.font.name : "null";
            Blasphemous.ModdingAPI.ModLog.Info(
                $"[PuppetDiag] P{slotIndex + 1}: root.activeInHierarchy={puppetGo.activeInHierarchy} root.position={puppetGo.transform.position} " +
                $"sr.enabled={sr.enabled} sr.sprite==null={sr.sprite == null} sr.sortingLayer={sr.sortingLayerName} sr.sortingOrder={sr.sortingOrder} " +
                $"anim.enabled={anim.enabled} anim.controller={ctrlName} " +
                $"nameTag.goActive={tm.gameObject.activeInHierarchy} nameTag.meshEnabled={meshState} nameTag.font={fontName} nameTag.text='{tm.text}'",
                Main.CoopLocal);
        }

        ApplyPuppetCosmetics(puppet);

        // Ocultar el penitente local vanilla de fondo para evitar duplicados en el cliente
        if (basePenitent.SpriteRenderer != null && slotIndex == 0)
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
            wanted.Add(sp.Root.transform);
        }
        else
        {
            foreach (var pp in puppets.Values)
            {
                if (pp.Root != null && !pp.IsDead) wanted.Add(pp.Root.transform);
            }
        }
        if (wanted.Count == 0)
        {
            int[] mine = CoopNetworkManager.LocalAssignedSlots;
            for (int m = 0; m < mine.Length && wanted.Count == 0; m++)
            {
                if (puppets.TryGetValue(mine[m], out PlayerPuppet lp) && lp.Root != null) wanted.Add(lp.Root.transform);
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

    private void UpdateClientLocalVitals(PlayerStateSync p)
    {
        try
        {
            Penitent penitent = Core.Logic?.Penitent;
            if (penitent != null && penitent.Stats != null)
            {
                if (penitent.Stats.Life != null)
                {
                    penitent.Stats.Life.Current = p.CurrentHp;
                }
                if (penitent.Stats.Fervour != null)
                {
                    penitent.Stats.Fervour.Current = p.CurrentFervour;
                }
                if (penitent.Stats.Flask != null)
                {
                    penitent.Stats.Flask.Current = p.Flasks;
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
