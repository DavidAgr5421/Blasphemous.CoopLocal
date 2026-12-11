using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Framework.FrameworkCore;
using Framework.Managers;
using FullSerializer;
using Steamworks;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Estado persistente de los objetos de la escena (prie-dieus, cofres, puertas, palancas, rompibles, coleccionables, pasadizos...)
/// que cada PC guarda en SU partida local. El anfitrión lo envía al cliente al entrar y cada vez que cambia, y el cliente lo
/// aplica con el mismo método que usa el juego al cargar una partida (SetCurrentPersistentState).
/// </summary>
internal static class CoopSceneStateSync
{
    private static readonly fsSerializer serializer = new fsSerializer();

    // El estado de estos se sincroniza por otras vías o es personal de cada jugador.
    private static bool IsExcluded(PersistentObject po)
    {
        string n = po.GetType().Name;
        return n == "PersistentEnemy" || n == "GuiltDropCollectibleItem" || n == "MiriamPortal" || n == "MiriamExit" || n == "MiriamStart";
    }

    // ------------------------------------------------------------------ anfitrión
    private static string hostScene = "";
    private static readonly Dictionary<string, string> hostSent = new Dictionary<string, string>();
    private static float nextScan;

    private static string CurrentScene()
    {
        try { return Core.LevelManager != null && Core.LevelManager.currentLevel != null ? Core.LevelManager.currentLevel.LevelName : ""; }
        catch (Exception) { return ""; }
    }

    private static bool Transitioning()
    {
        try { return Core.LevelManager == null || Core.LevelManager.InsideChangeLevel; }
        catch (Exception) { return true; }
    }

    // Cached scene objects: FindObjectsOfType scans the whole scene, so it never runs inside the steady-state tick.
    // It runs at scene load and once more ObjectRescanDelaySeconds later (objects spawned after the load); the full
    // capture for a joining client rescans on its own. Destroyed objects are skipped by the null check at capture time.
    private const float ObjectRescanDelaySeconds = 20f;
    // Time-sliced sweep: objects are captured until this budget is spent (at least one per frame), so one frame never
    // pays for FullSerializer on many objects at once. Entries that changed are sent in small packets over the next frames.
    private const float SweepBudgetMs = 0.35f;
    private const int BroadcastEntriesPerFrame = 24;
    private static List<PersistentObject> hostObjects;
    private static bool hostObjectsRescanPending;
    private static float hostObjectsRescanAt;
    // Current sweep: only entries that differ from what was last sent are kept; hostSent is updated when they go out.
    private static List<PersistentObject> sweepObjects;
    private static Dictionary<string, string> sweepChanged;
    private static string sweepScene = "";
    private static int sweepIndex = -1;
    // Changed entries of a finished sweep waiting to be broadcast a few per frame.
    private static List<KeyValuePair<string, string>> outbox;
    private static int outboxIndex;
    private static string outboxScene = "";

    private static List<PersistentObject> ScanHostObjects()
    {
        var list = new List<PersistentObject>();
        foreach (PersistentObject po in UnityEngine.Object.FindObjectsOfType<PersistentObject>())
        {
            if (po != null && !IsExcluded(po)) list.Add(po);
        }
        return list;
    }

    private static List<PersistentObject> CachedHostObjects()
    {
        float now = Time.unscaledTime;
        if (hostObjects == null)
        {
            hostObjects = ScanHostObjects();
            hostObjectsRescanPending = true;
            hostObjectsRescanAt = now + ObjectRescanDelaySeconds;
        }
        else if (hostObjectsRescanPending && now >= hostObjectsRescanAt)
        {
            hostObjects = ScanHostObjects();
            hostObjectsRescanPending = false;
        }
        return hostObjects;
    }

    private static string CaptureJson(PersistentObject po, out string id)
    {
        id = null;
        if (po == null || po.gameObject == null || !po.gameObject.activeInHierarchy) return null;
        try
        {
            if (po.IsIgnoringPersistence()) return null;
            string pid = po.GetPersistenID();
            if (string.IsNullOrEmpty(pid)) return null;
            PersistentManager.PersistentData data = po.GetCurrentPersistentState("", false);
            if (data == null) return null;
            fsData fs;
            if (serializer.TrySerialize(typeof(PersistentManager.PersistentData), data, out fs).Failed) return null;
            id = pid;
            return fsJsonPrinter.CompressedJson(fs);
        }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopSceneStateSync:capture"); return null; }
    }

    // Same filter as the original FindObjectsOfType scan: only objects that are active in the hierarchy count.
    private static void CaptureInto(PersistentObject po, Dictionary<string, string> into)
    {
        string id;
        string json = CaptureJson(po, out id);
        if (json != null) into[id] = json;
    }

    /// <summary>Full capture with a fresh object scan (used for a client that just joined).</summary>
    private static Dictionary<string, string> Capture()
    {
        hostObjects = null;
        var result = new Dictionary<string, string>();
        foreach (PersistentObject po in CachedHostObjects()) CaptureInto(po, result);
        return result;
    }

    private static void ResetHostSweep()
    {
        sweepIndex = -1;
        sweepObjects = null;
        sweepChanged = null;
        outbox = null;
        outboxIndex = 0;
    }

    /// <summary>Cada ~2 s revisa la escena y envía a los clientes solo lo que cambió. Captura y envío se reparten entre frames con presupuesto de tiempo.</summary>
    internal static void HostTick()
    {
        // 1. Drain a finished sweep a few entries per frame (dropped when the level changed meanwhile).
        if (outbox != null)
        {
            if (Transitioning() || !string.Equals(CurrentScene(), outboxScene, StringComparison.Ordinal)) { outbox = null; return; }
            int stop = Math.Min(outboxIndex + BroadcastEntriesPerFrame, outbox.Count);
            var part = new Dictionary<string, string>();
            for (; outboxIndex < stop; outboxIndex++)
            {
                KeyValuePair<string, string> kv = outbox[outboxIndex];
                hostSent[kv.Key] = kv.Value;
                part[kv.Key] = kv.Value;
            }
            if (part.Count > 0) Broadcast(outboxScene, part);
            if (outboxIndex >= outbox.Count) outbox = null;
            return;
        }

        // 2. Start a sweep every ~2 s.
        if (sweepIndex < 0)
        {
            if (Time.unscaledTime < nextScan) return;
            nextScan = Time.unscaledTime + 2f;
            if (Transitioning()) return;
            string scene = CurrentScene();
            if (scene.Length == 0) return;
            if (scene != hostScene) { hostScene = scene; hostSent.Clear(); hostObjects = null; ResetHostSweep(); nextScan = Time.unscaledTime + 3f; return; } // deja cargar la escena

            sweepScene = scene;
            sweepObjects = CachedHostObjects();
            sweepChanged = new Dictionary<string, string>();
            sweepIndex = 0;
            return; // the (rare) object scan, if any, already used this frame
        }

        // 3. Capture objects until the frame budget is spent; keep only the ones that differ from what was sent.
        long budgetTicks = (long)(SweepBudgetMs * 0.001f * System.Diagnostics.Stopwatch.Frequency);
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (sweepIndex < sweepObjects.Count)
        {
            string id;
            string json = CaptureJson(sweepObjects[sweepIndex], out id);
            sweepIndex++;
            if (json != null)
            {
                string old;
                if (!hostSent.TryGetValue(id, out old) || old != json) sweepChanged[id] = json;
            }
            if (System.Diagnostics.Stopwatch.GetTimestamp() - start >= budgetTicks) break;
        }
        if (sweepIndex < sweepObjects.Count) return;

        // Sweep complete: discard it if the level changed meanwhile, otherwise queue what changed.
        var changed = sweepChanged;
        string doneScene = sweepScene;
        sweepIndex = -1;
        sweepObjects = null;
        sweepChanged = null;
        if (Transitioning() || !string.Equals(CurrentScene(), doneScene, StringComparison.Ordinal)) return;
        if (changed.Count == 0) return;
        outbox = new List<KeyValuePair<string, string>>(changed);
        outboxIndex = 0;
        outboxScene = doneScene;
    }

    private static void Broadcast(string scene, Dictionary<string, string> entries)
    {
        byte[] packet = Serialize(scene, entries);
        foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
            CoopNetworkManager.SendPacket(id, packet, 0, EP2PSend.k_EP2PSendReliable);
    }

    /// <summary>Estado completo de la escena actual para un cliente que acaba de entrar / cargar la escena.</summary>
    internal static void SendFullTo(CSteamID target)
    {
        if (!CoopNetworkManager.IsOnlineHost || Transitioning()) return;
        string scene = CurrentScene();
        if (scene.Length == 0) return;
        var now = Capture();
        hostScene = scene;
        foreach (var kv in now) hostSent[kv.Key] = kv.Value;
        CoopNetworkManager.SendPacket(target, Serialize(scene, now), 0, EP2PSend.k_EP2PSendReliable);
    }

    private static byte[] Serialize(string scene, Dictionary<string, string> entries)
    {
        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8))
        {
            w.Write((byte)CoopPacketType.SceneState);
            w.Write(scene);
            w.Write(entries.Count);
            foreach (var kv in entries) { w.Write(kv.Key); w.Write(kv.Value); }
            return ms.ToArray();
        }
    }

    // ------------------------------------------------------------------ cliente
    private static string pendingScene = "";
    private static readonly Dictionary<string, string> pending = new Dictionary<string, string>();
    private static readonly Dictionary<string, string> applied = new Dictionary<string, string>();
    private static string appliedScene = "";
    private static float pendingUntil;
    private const float ClientObjectRefreshSeconds = 2f; // short: an object spawned after the packet must be found while entries are pending
    private static List<PersistentObject> clientObjects;
    private static float clientObjectsRefreshAt;

    internal static void Receive(byte[] data)
    {
        using (MemoryStream ms = new MemoryStream(data))
        using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
        {
            r.ReadByte();
            string scene = r.ReadString();
            int n = r.ReadInt32();
            if (!string.Equals(scene, pendingScene, StringComparison.OrdinalIgnoreCase)) { pending.Clear(); pendingScene = scene; }
            for (int i = 0; i < n; i++) { string id = r.ReadString(); pending[id] = r.ReadString(); }
        }
        pendingUntil = Time.unscaledTime + 25f;
        clientObjects = null; // a new packet may follow new objects: rescan once
        TryApply();
    }

    internal static void TryApply()
    {
        if (pending.Count == 0) return;
        if (Time.unscaledTime > pendingUntil) { pending.Clear(); return; }
        if (Transitioning()) return;
        string scene = CurrentScene();
        if (!string.Equals(scene, pendingScene, StringComparison.OrdinalIgnoreCase)) return;
        if (!string.Equals(scene, appliedScene, StringComparison.OrdinalIgnoreCase)) { applied.Clear(); appliedScene = scene; }

        // Objects are cached while entries are pending: a scan runs on a new packet, scene change, or every ClientObjectRefreshSeconds.
        float now = Time.unscaledTime;
        if (clientObjects == null || now >= clientObjectsRefreshAt)
        {
            clientObjects = new List<PersistentObject>();
            foreach (PersistentObject found in UnityEngine.Object.FindObjectsOfType<PersistentObject>())
            {
                if (found != null && !IsExcluded(found)) clientObjects.Add(found);
            }
            clientObjectsRefreshAt = now + ClientObjectRefreshSeconds;
        }

        var done = new List<string>();
        foreach (PersistentObject po in clientObjects)
        {
            if (po == null || po.gameObject == null || !po.gameObject.activeInHierarchy) continue;
            try
            {
                if (po.IsIgnoringPersistence()) continue;
                string id = po.GetPersistenID();
                string json;
                if (string.IsNullOrEmpty(id) || !pending.TryGetValue(id, out json)) continue;
                string prev;
                if (applied.TryGetValue(id, out prev) && prev == json) { done.Add(id); continue; }

                fsData fs;
                if (fsJsonParser.Parse(json, out fs).Failed) { done.Add(id); continue; }
                object obj = null;
                if (serializer.TryDeserialize(fs, typeof(PersistentManager.PersistentData), ref obj).Failed) { done.Add(id); continue; }
                PersistentManager.PersistentData pd = obj as PersistentManager.PersistentData;
                if (pd != null) po.SetCurrentPersistentState(pd, false, "");
                applied[id] = json;
                done.Add(id);
            }
            catch (Exception e) { SwallowedExceptions.Report(e, "CoopSceneStateSync:apply"); }
        }
        // Lo que no se encontró se reintenta (el objeto puede no haberse creado aún); lo aplicado sale de la cola.
        for (int i = 0; i < done.Count; i++) pending.Remove(done[i]);
    }
}
