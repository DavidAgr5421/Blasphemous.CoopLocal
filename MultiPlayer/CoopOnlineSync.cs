using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HarmonyLib;
using Steamworks;
using Tools.Level.Interactables;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Datos cosméticos y de mundo que el anfitrión envía al cliente online y que no viajan en WorldState:
/// nombre / color / skin de cada puesto (para dibujar bien los títeres) y qué prie-dieus de la escena están encendidos.
/// </summary>
internal static class CoopOnlineSync
{
    // ------------------------------------------------------------------ SlotInfo (nombre, color, skin por puesto)
    internal static byte[] SerializeSlotInfo()
    {
        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8))
        {
            w.Write((byte)CoopPacketType.SlotInfo);
            w.Write((byte)4);
            for (int i = 0; i < 4; i++)
            {
                var s = CoopGameConfig.Slots[i];
                w.Write(s.Name ?? "");
                w.Write((byte)Mathf.Clamp(s.ColorIndex, 0, 255));
                w.Write(s.SkinId ?? "");
            }
            return ms.ToArray();
        }
    }

    internal static void SendSlotInfoToAll()
    {
        if (!CoopNetworkManager.IsOnlineHost) return;
        byte[] packet = SerializeSlotInfo();
        foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
            CoopNetworkManager.SendPacket(id, packet, 0, EP2PSend.k_EP2PSendReliable);
    }

    internal static void ApplySlotInfo(byte[] data)
    {
        using (MemoryStream ms = new MemoryStream(data))
        using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
        {
            r.ReadByte();
            int n = r.ReadByte();
            for (int i = 0; i < n; i++)
            {
                string name = r.ReadString();
                int color = r.ReadByte();
                string skin = r.ReadString();
                if (i >= 4) continue;
                var s = CoopGameConfig.Slots[i];
                // Los puestos de ESTE cliente conservan el nombre y la skin que él mismo eligió (the host may still
                // impose the label color when it preset that slot, so the color always comes from the host).
                if (CoopNetworkManager.IsLocalSlot(i))
                {
                    s.ColorIndex = color;
                    ApplyLocalPlayerToSlot(i, includeColor: false);
                    continue;
                }
                if (!string.IsNullOrEmpty(name)) s.Name = name;
                s.ColorIndex = color;
                if (!string.IsNullOrEmpty(skin)) s.SkinId = skin;
            }
        }
        CoopClientWorldSync.Instance?.RefreshPuppetCosmetics();
    }

    /// <summary>
    /// Client: copies this PC's own online players (OnlineLocalPlayers) into CoopGameConfig.Slots of their assigned
    /// host slots, so the puppets that represent them show the chosen name / color / skin, and refreshes the puppets.
    /// </summary>
    internal static void ApplyLocalPlayersToSlots()
    {
        if (!CoopNetworkManager.IsOnlineClient) return;
        for (int i = 0; i < OnlineLocalPlayers.Count; i++)
        {
            int slot = OnlineLocalPlayers.All[i].Slot;
            if (slot >= 0 && slot < 4) ApplyLocalPlayerToSlot(slot, includeColor: true);
        }
        CoopClientWorldSync.Instance?.RefreshPuppetCosmetics();
    }

    private static void ApplyLocalPlayerToSlot(int slot, bool includeColor)
    {
        OnlineLocalPlayer lp = OnlineLocalPlayers.BySlot(slot);
        if (lp == null) return;
        var s = CoopGameConfig.Slots[slot];
        if (!string.IsNullOrEmpty(lp.Name)) s.Name = lp.Name;
        if (includeColor) s.ColorIndex = Mathf.Clamp(lp.ColorIndex, 0, CoopGameConfig.Palette.Length - 1);
        if (!string.IsNullOrEmpty(lp.SkinId)) s.SkinId = lp.SkinId;
    }

    // ------------------------------------------------------------------ Prie-dieus encendidos
    internal static string PrieKey(PrieDieu p)
    {
        Vector3 pos = p.transform.position;
        return Mathf.RoundToInt(pos.x * 10f) + "_" + Mathf.RoundToInt(pos.y * 10f);
    }

    internal static byte[] SerializePrieDieus()
    {
        var lit = new List<string>();
        foreach (PrieDieu p in UnityEngine.Object.FindObjectsOfType<PrieDieu>())
            if (p != null && p.Ligthed) lit.Add(PrieKey(p));
        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8))
        {
            w.Write((byte)CoopPacketType.PrieDieuState);
            w.Write((ushort)lit.Count);
            foreach (string k in lit) w.Write(k);
            return ms.ToArray();
        }
    }

    internal static void SendPrieDieusTo(CSteamID target)
    {
        if (!CoopNetworkManager.IsOnlineHost) return;
        CoopNetworkManager.SendPacket(target, SerializePrieDieus(), 0, EP2PSend.k_EP2PSendReliable);
    }

    internal static void SendPrieDieusToAll()
    {
        if (!CoopNetworkManager.IsOnlineHost) return;
        byte[] packet = SerializePrieDieus();
        foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
            CoopNetworkManager.SendPacket(id, packet, 0, EP2PSend.k_EP2PSendReliable);
    }

    private static readonly HashSet<string> pendingLit = new HashSet<string>();
    private static float pendingUntil;

    internal static void ReceivePrieDieus(byte[] data)
    {
        using (MemoryStream ms = new MemoryStream(data))
        using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
        {
            r.ReadByte();
            int n = r.ReadUInt16();
            pendingLit.Clear();
            for (int i = 0; i < n; i++) pendingLit.Add(r.ReadString());
        }
        pendingUntil = Time.unscaledTime + 25f;
        TryApplyPendingPrieDieus();
    }

    /// <summary>Se reintenta unos segundos: la escena del cliente puede no haber terminado de cargar cuando llega el paquete.</summary>
    internal static void TryApplyPendingPrieDieus()
    {
        if (pendingLit.Count == 0) return;
        if (Time.unscaledTime > pendingUntil) { pendingLit.Clear(); return; }
        foreach (PrieDieu p in UnityEngine.Object.FindObjectsOfType<PrieDieu>())
        {
            if (p == null || p.Ligthed) continue;
            if (pendingLit.Contains(PrieKey(p)))
            {
                try { p.Ligthed = true; }
                catch (Exception e) { SwallowedExceptions.Report(e, "CoopOnlineSync:prie"); }
            }
        }
    }
}

/// <summary>Host: streams the prie-dieu kneel and shrine animations (interactorAnimator + interactableAnimator) to online clients.</summary>
internal static class CoopHostPrieKneel
{
    private static readonly Dictionary<string, int> lastHash = new Dictionary<string, int>();
    private static readonly Dictionary<string, int> lastShrineHash = new Dictionary<string, int>();

    private static void Send(PrieDieu prie, byte kind, int hash, float norm, bool flip)
    {
        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8))
        {
            w.Write((byte)CoopPacketType.PrieDieuAnim);
            w.Write(CoopOnlineSync.PrieKey(prie));
            w.Write(kind);
            w.Write(hash);
            w.Write(norm);
            w.Write(flip);
            byte[] packet = ms.ToArray();
            foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
                CoopNetworkManager.SendPacket(id, packet, 0, EP2PSend.k_EP2PSendReliable);
        }
    }

    internal static void Sample(PrieDieu prie, Animator anim, SpriteRenderer entityRenderer, Animator shrineAnim = null)
    {
        if (!CoopNetworkManager.IsOnlineHost || prie == null) return;
        string key = CoopOnlineSync.PrieKey(prie);

        if (anim != null && anim.gameObject.activeInHierarchy && anim.isActiveAndEnabled)
        {
            AnimatorStateInfo st = anim.IsInTransition(0) ? anim.GetNextAnimatorStateInfo(0) : anim.GetCurrentAnimatorStateInfo(0);
            if (st.fullPathHash != 0 && (!lastHash.TryGetValue(key, out int prev) || prev != st.fullPathHash))
            {
                lastHash[key] = st.fullPathHash;
                Send(prie, 1, st.fullPathHash, st.normalizedTime, entityRenderer != null && entityRenderer.flipX);
            }
        }

        if (shrineAnim != null && shrineAnim.gameObject.activeInHierarchy && shrineAnim.isActiveAndEnabled)
        {
            AnimatorStateInfo st = shrineAnim.IsInTransition(0) ? shrineAnim.GetNextAnimatorStateInfo(0) : shrineAnim.GetCurrentAnimatorStateInfo(0);
            if (st.fullPathHash != 0 && (!lastShrineHash.TryGetValue(key, out int prevShrine) || prevShrine != st.fullPathHash))
            {
                lastShrineHash[key] = st.fullPathHash;
                Send(prie, 3, st.fullPathHash, st.normalizedTime, false);
            }
        }
    }

    internal static void OnUse(PrieDieu prie, Animator anim, SpriteRenderer entityRenderer, Animator shrineAnim = null)
    {
        if (!CoopNetworkManager.IsOnlineHost || prie == null) return;
        string key = CoopOnlineSync.PrieKey(prie);
        lastHash.Remove(key);
        lastShrineHash.Remove(key);
        prie.StartCoroutine(SampleNextFrame(prie, anim, entityRenderer, shrineAnim));
    }

    private static IEnumerator SampleNextFrame(PrieDieu prie, Animator anim, SpriteRenderer entityRenderer, Animator shrineAnim)
    {
        yield return null;
        Sample(prie, anim, entityRenderer, shrineAnim);
    }

    internal static void OnEnd(PrieDieu prie)
    {
        if (!CoopNetworkManager.IsOnlineHost || prie == null) return;
        string key = CoopOnlineSync.PrieKey(prie);
        lastHash.Remove(key);
        lastShrineHash.Remove(key);
        Send(prie, 2, 0, 0f, false);
    }
}

/// <summary>Cuando el anfitrión enciende un prie-dieu, los clientes lo ven encendido al instante.</summary>
[HarmonyPatch(typeof(PrieDieu), "ShallowActivationLogic")]
internal static class PrieDieu_Activation_OnlineSync_Patch
{
    private static void Postfix()
    {
        if (CoopNetworkManager.IsOnlineHost) CoopOnlineSync.SendPrieDieusToAll();
    }
}
