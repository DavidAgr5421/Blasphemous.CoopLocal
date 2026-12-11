using System;
using System.Collections.Generic;
using System.Reflection;
using Framework.Managers;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Entities.Audio;
using HarmonyLib;
using Steamworks;
using UnityEngine;
using FmodInstance = FMOD.Studio.EventInstance;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Sounds of enemy / boss attack code for the online client (its attack mirrors are script-less and silent).
///
/// Rule (each sound heard exactly once on the client):
/// - "Mirrored" sounds: started through FMODAudioManager (PlayOneShot, EventOneShotPanned, PlaySfx, PlaySfxOnCatalog,
///   CreateEvent, CreateCatalogEvent) with a call stack of pure enemy / boss code (AttackSpawnOrigin.Enemy: no player
///   or mod code), EXCEPT body sounds of a synced enemy emitted through its EntityAudio (the client puppet plays those
///   itself from its own animation events) and boss-fight music (Bosses.BossFight).
/// - Host: sends mirrored sounds (one-shots unreliable, loop start / stop reliable, loop position + keep-alive unreliable).
/// - Client: mutes / skips its own local mirrored sounds (same classifier) and plays the host's instead. Everything else
///   (own players, UI, music, ambience, puppet bodies, mod-driven sounds) stays local on both sides.
/// Persistent (non one-shot) instances become loops tied to a transient id: stopped on the host's stop, on a 4 s
/// keep-alive timeout, on scene change and on session reset.
/// </summary>
internal static class EnemySyncAttacksAudio
{
    private const int MaxStackFrames = 48;
    private const int MaxOneShotsPerFrame = 16;
    private const int MaxWatched = 256;
    private const int MaxHostLoops = 32;
    private const int MaxClientLoops = 32;
    private const float RangeSqr = 40f * 40f;
    private const float LoopMoveInterval = 0.1f;
    private const float LoopKeepAlive = 1f;
    private const float LoopMoveEpsilonSqr = 0.2f * 0.2f;
    private const float ClientLoopTimeout = 4f;
    private const float NeverStartedTimeout = 30f;
    private const float StoppedTimeout = 10f;

    private static readonly List<string> FrameScratch = new List<string>(MaxStackFrames);

    /// <summary>Set while the client plays a received sound through the game's API (never re-classified).</summary>
    private static bool _applyingRemote;

    /// <summary>Depth of EntityAudio calls of a synced enemy body (local on both sides).</summary>
    private static int _puppetBodyDepth;

    private static bool HostActive => CoopNetworkManager.IsOnlineHost && CoopNetworkManager.ConnectedClientCount > 0;
    private static bool ClientActive => !CoopNetworkManager.IsOnlineHost && CoopNetworkManager.IsOnlineClient;

    // ------------------------------------------------------------------ classification

    /// <summary>True if the sound currently being started is a mirrored enemy / boss attack sound.</summary>
    private static bool IsMirroredSound()
    {
        if (_applyingRemote || _puppetBodyDepth > 0) return false;
        FrameScratch.Clear();
        var st = new System.Diagnostics.StackTrace(1, false);
        int n = Math.Min(st.FrameCount, MaxStackFrames);
        for (int i = 0; i < n; i++)
        {
            MethodBase m = st.GetFrame(i)?.GetMethod();
            if (m == null) continue;
            Type t = m.DeclaringType;
            string name = t != null ? t.FullName : "";
            // Boss-fight music / its sync helper: parameter-driven, local on both sides.
            if (name.IndexOf("Gameplay.GameControllers.Bosses.BossFight.", StringComparison.Ordinal) >= 0
                || name.IndexOf("BossAudioSyncHelper", StringComparison.Ordinal) >= 0)
                return false;
            FrameScratch.Add(name + "::" + m.Name);
        }
        return AttackSpawnOrigin.Classify(FrameScratch) == AttackSpawnOrigin.Enemy;
    }

    /// <summary>EntityAudio of an enemy body the client has a puppet of (host: synced enemy; client: puppet).</summary>
    private static bool IsPuppetBody(EntityAudio audio)
    {
        if (audio == null) return false;
        if (ClientActive) return audio.GetComponentInParent<CoopEnemyPuppet>() != null;
        Enemy enemy = audio.GetComponentInParent<Enemy>();
        return enemy != null && EnemySyncRegistry.TryGetNetId(enemy, out _);
    }

    internal static void EnterEntityAudio(EntityAudio audio, out bool entered)
    {
        entered = false;
        if (!HostActive && !ClientActive) return;
        if (!IsPuppetBody(audio)) return;
        _puppetBodyDepth++;
        entered = true;
    }

    internal static void ExitEntityAudio(bool entered)
    {
        if (entered && _puppetBodyDepth > 0) _puppetBodyDepth--;
    }

    // ------------------------------------------------------------------ shared helpers

    private static bool HasPos(Vector3 p) => p.x != 0f || p.y != 0f;

    private static string EventName(FmodInstance inst)
    {
        try
        {
            if (inst.getDescription(out FMOD.Studio.EventDescription desc) != FMOD.RESULT.OK) return "";
            if (desc.getPath(out string path) == FMOD.RESULT.OK && !string.IsNullOrEmpty(path)) return path;
            if (desc.getID(out Guid id) == FMOD.RESULT.OK) return id.ToString("B");
        }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:EventName"); }
        return "";
    }

    private static string EventName(Guid guid)
    {
        try
        {
            FMOD.Studio.EventDescription desc = FMODUnity.RuntimeManager.GetEventDescription(guid);
            if (desc.getPath(out string path) == FMOD.RESULT.OK && !string.IsNullOrEmpty(path)) return path;
        }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:EventNameGuid"); }
        return guid.ToString("B");
    }

    private static bool TryGetPosition(FmodInstance inst, out Vector2 pos)
    {
        pos = Vector2.zero;
        try
        {
            if (inst.get3DAttributes(out FMOD.ATTRIBUTES_3D a) != FMOD.RESULT.OK) return false;
            pos = new Vector2(a.position.x, a.position.y);
            return pos.x != 0f || pos.y != 0f;
        }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:get3D"); }
        return false;
    }

    // ------------------------------------------------------------------ host

    private sealed class Watched
    {
        public FmodInstance Inst;
        public Vector2 CreatePos;
        public bool HasCreatePos;
        public bool Playing;
        public bool EverPlayed;
        public ushort LoopId;
        public string Event = "";
        public float LastActive;
        public Vector2 LastSentPos;
        public float NextMove;
        public float NextKeepAlive;
    }

    private static readonly List<Watched> HostWatched = new List<Watched>();
    private static readonly List<AttackSoundEntry> HostOut = new List<AttackSoundEntry>();
    private static readonly AttackSoundDedupe HostDedupe = new AttackSoundDedupe();
    private static readonly List<Vector2> PlayerPositions = new List<Vector2>();
    private static readonly Dictionary<string, int> HostSentPerEvent = new Dictionary<string, int>();
    private static int _playerPosFrame = -1;
    private static int _oneShotFrame = -1;
    private static int _oneShotsThisFrame;
    private static int _hostLoops;
    private static ushort _lastLoopId;
    private static string _hostScene = "";
    private static int _hostDropped;

    private static void HostResetIfSceneChanged()
    {
        string scene = EnemySyncRegistry.GetCurrentSceneName();
        if (scene == _hostScene) return;
        if (HostSentPerEvent.Count > 0 || _hostDropped > 0)
        {
            var parts = new List<string>();
            foreach (var kv in HostSentPerEvent) parts.Add(kv.Key + "=" + kv.Value);
            DashParryDebugLog.LogOnce("EnemySync.soundStats." + _hostScene,
                $"[EnemySync][Sounds] host escena '{_hostScene}': descartados={_hostDropped} enviados[{string.Join(", ", parts.ToArray())}]");
        }
        _hostScene = scene;
        HostWatched.Clear(); // the scene's instances die with it; the client stops its loops on its own scene change
        HostOut.Clear();
        HostDedupe.Clear();
        HostSentPerEvent.Clear();
        _hostLoops = 0;
        _hostDropped = 0;
    }

    private static bool InPlayerRange(Vector2 p)
    {
        if (EnemySyncWorld.BossActive) return true;
        if (_playerPosFrame != Time.frameCount)
        {
            _playerPosFrame = Time.frameCount;
            PlayerPositions.Clear();
            for (int i = 0; i < CoopPlayerRegistry.MaxPlayers; i++)
            {
                Gameplay.GameControllers.Penitent.Penitent pen = CoopPlayerRegistry.GetSlot(i)?.Instance;
                if (pen == null && i == 0) pen = Core.Logic?.Penitent;
                if (pen == null || !pen.gameObject.activeInHierarchy) continue;
                Vector3 pp = pen.transform.position;
                PlayerPositions.Add(new Vector2(pp.x, pp.y));
            }
        }
        if (PlayerPositions.Count == 0) return true;
        for (int i = 0; i < PlayerPositions.Count; i++)
            if ((PlayerPositions[i] - p).sqrMagnitude <= RangeSqr) return true;
        return false;
    }

    private static void CountSent(string ev, string what)
    {
        HostSentPerEvent.TryGetValue(ev, out int c);
        HostSentPerEvent[ev] = c + 1;
        DashParryDebugLog.LogOnce("EnemySync.soundSent." + _hostScene + "." + ev, $"[EnemySync][Sounds] host envia {what} '{ev}'");
    }

    /// <summary>Queue a one-shot kind (OneShot / Sfx / CatalogSfx) after range, dedupe and per-frame checks.</summary>
    private static void HostQueueOneShot(byte kind, string ev, bool hasPos, Vector2 pos, float delay)
    {
        if (string.IsNullOrEmpty(ev)) return;
        HostResetIfSceneChanged();
        if (hasPos && !InPlayerRange(pos)) return;
        if (_oneShotFrame != Time.frameCount) { _oneShotFrame = Time.frameCount; _oneShotsThisFrame = 0; }
        if (_oneShotsThisFrame >= MaxOneShotsPerFrame || !HostDedupe.Accept(ev, hasPos, pos.x, pos.y, Time.realtimeSinceStartup))
        {
            _hostDropped++;
            return;
        }
        _oneShotsThisFrame++;
        HostOut.Add(new AttackSoundEntry
        {
            Kind = kind,
            Flags = hasPos ? AttackSoundFlags.HasPosition : (byte)0,
            Event = AttackSoundCodec.ClampEvent(ev),
            X = pos.x,
            Y = pos.y,
            DelayMs = (ushort)Mathf.Clamp(Mathf.RoundToInt(delay * 1000f), 0, ushort.MaxValue)
        });
        CountSent(ev, kind == AttackSoundKind.OneShot ? "one-shot" : kind == AttackSoundKind.Sfx ? "sfx" : "sfx de catalogo");
    }

    /// <summary>Host: an instance created by enemy code; its start / stop edges are detected by polling.</summary>
    private static void HostWatch(FmodInstance inst, Vector3 createPos)
    {
        HostResetIfSceneChanged();
        for (int i = 0; i < HostWatched.Count; i++)
            if (HostWatched[i].Inst.handle == inst.handle) return;
        if (HostWatched.Count >= MaxWatched)
        {
            int victim = HostWatched.FindIndex(w => !w.Playing && w.LoopId == 0);
            if (victim < 0) { _hostDropped++; return; }
            HostWatched.RemoveAt(victim);
        }
        HostWatched.Add(new Watched
        {
            Inst = inst,
            CreatePos = new Vector2(createPos.x, createPos.y),
            HasCreatePos = HasPos(createPos),
            LastActive = Time.unscaledTime
        });
    }

    private static void HostStopLoop(Watched w)
    {
        if (w.LoopId == 0) return;
        HostOut.Add(new AttackSoundEntry { Kind = AttackSoundKind.LoopStop, LoopId = w.LoopId });
        w.LoopId = 0;
        if (_hostLoops > 0) _hostLoops--;
    }

    private static void HostPollWatched()
    {
        float now = Time.unscaledTime;
        for (int i = HostWatched.Count - 1; i >= 0; i--)
        {
            Watched w = HostWatched[i];
            bool valid;
            FMOD.Studio.PLAYBACK_STATE state = FMOD.Studio.PLAYBACK_STATE.STOPPED;
            try { valid = w.Inst.isValid() && w.Inst.getPlaybackState(out state) == FMOD.RESULT.OK; }
            catch { valid = false; }
            if (!valid)
            {
                HostStopLoop(w);
                HostWatched.RemoveAt(i);
                continue;
            }
            bool playing = state == FMOD.Studio.PLAYBACK_STATE.PLAYING || state == FMOD.Studio.PLAYBACK_STATE.STARTING
                || state == FMOD.Studio.PLAYBACK_STATE.SUSTAINING;
            bool hasPos = TryGetPosition(w.Inst, out Vector2 pos);
            if (!hasPos && w.HasCreatePos) { pos = w.CreatePos; hasPos = true; }

            if (playing && !w.Playing)
            {
                w.Playing = true;
                w.EverPlayed = true;
                w.LastActive = now;
                if (string.IsNullOrEmpty(w.Event)) w.Event = EventName(w.Inst);
                bool oneShot = true;
                try
                {
                    if (w.Inst.getDescription(out FMOD.Studio.EventDescription desc) == FMOD.RESULT.OK)
                        desc.isOneshot(out oneShot);
                }
                catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:isOneshot"); }
                if (oneShot)
                {
                    HostQueueOneShot(AttackSoundKind.OneShot, w.Event, hasPos, pos, 0f);
                }
                else if (!string.IsNullOrEmpty(w.Event) && _hostLoops < MaxHostLoops && (!hasPos || InPlayerRange(pos)))
                {
                    _lastLoopId = AttackMirrorCodec.NextId(_lastLoopId);
                    w.LoopId = _lastLoopId;
                    w.LastSentPos = pos;
                    w.NextMove = now + LoopMoveInterval;
                    w.NextKeepAlive = now + LoopKeepAlive;
                    _hostLoops++;
                    HostOut.Add(new AttackSoundEntry
                    {
                        Kind = AttackSoundKind.LoopStart,
                        Flags = hasPos ? AttackSoundFlags.HasPosition : (byte)0,
                        LoopId = w.LoopId,
                        Event = AttackSoundCodec.ClampEvent(w.Event),
                        X = pos.x,
                        Y = pos.y
                    });
                    CountSent(w.Event, "loop id=" + w.LoopId);
                }
                else
                {
                    _hostDropped++;
                }
            }
            else if (!playing && w.Playing)
            {
                w.Playing = false;
                w.LastActive = now;
                HostStopLoop(w);
            }
            else if (playing && w.LoopId != 0 && now >= w.NextMove)
            {
                w.NextMove = now + LoopMoveInterval;
                bool moved = hasPos && (pos - w.LastSentPos).sqrMagnitude > LoopMoveEpsilonSqr;
                if (moved || now >= w.NextKeepAlive)
                {
                    w.NextKeepAlive = now + LoopKeepAlive;
                    w.LastSentPos = pos;
                    HostOut.Add(new AttackSoundEntry
                    {
                        Kind = AttackSoundKind.LoopMove,
                        Flags = hasPos ? AttackSoundFlags.HasPosition : (byte)0,
                        LoopId = w.LoopId,
                        X = pos.x,
                        Y = pos.y
                    });
                }
            }
            else if (!playing && now - w.LastActive > (w.EverPlayed ? StoppedTimeout : NeverStartedTimeout))
            {
                HostWatched.RemoveAt(i); // idle: never (re)started
            }
        }
    }

    private static void Broadcast(byte[] packet, bool reliable)
    {
        foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
        {
            if (reliable) CoopNetworkManager.SendPacket(id, packet, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
            else CoopNetworkManager.SendPacket(id, packet, CoopNetworkManager.CHANNEL_STATE, EP2PSend.k_EP2PSendUnreliableNoDelay);
        }
    }

    private static void Flush(List<AttackSoundEntry> entries, bool reliable, ushort sceneHash)
    {
        for (int start = 0; start < entries.Count; start += AttackSoundCodec.MaxEntriesPerPacket)
        {
            int n = Math.Min(AttackSoundCodec.MaxEntriesPerPacket, entries.Count - start);
            Broadcast(AttackSoundCodec.Serialize(new AttackSoundData { SceneHash = sceneHash, Entries = entries.GetRange(start, n).ToArray() }), reliable);
        }
    }

    /// <summary>Host, every frame while clients are connected.</summary>
    internal static void HostTick()
    {
        if (!CoopNetworkManager.IsOnlineHost) return;
        try
        {
            HostResetIfSceneChanged();
            HostPollWatched();
            if (HostOut.Count == 0) return;
            ushort sceneHash = EnemySyncRegistry.SceneHash16();
            var reliable = new List<AttackSoundEntry>();
            var unreliable = new List<AttackSoundEntry>();
            foreach (AttackSoundEntry e in HostOut) (AttackSoundKind.IsReliable(e.Kind) ? reliable : unreliable).Add(e);
            HostOut.Clear();
            Flush(reliable, true, sceneHash);
            Flush(unreliable, false, sceneHash);
        }
        catch (Exception ex)
        {
            HostOut.Clear();
            DashParryDebugLog.LogOnce("EnemySync.soundHostFail." + _hostScene, $"[EnemySync][Sounds] host tick failed: {ex}", true);
        }
    }

    // ------------------------------------------------------------------ client

    private sealed class RemoteLoop
    {
        public FmodInstance Inst;
        public string Event = "";
        public float LastRecv;
    }

    private static readonly Dictionary<ushort, RemoteLoop> ClientLoops = new Dictionary<ushort, RemoteLoop>();
    private static readonly AttackSoundDedupe ClientDedupe = new AttackSoundDedupe();
    private static string _clientScene = "";
    private static int _played, _suppressed, _failed, _loopTimeouts;

    private static void ClientResetIfSceneChanged()
    {
        string scene = EnemySyncRegistry.GetCurrentSceneName();
        if (scene == _clientScene) return;
        if (_played > 0 || _suppressed > 0)
            DashParryDebugLog.LogOnce("EnemySync.soundClientStats." + _clientScene,
                $"[EnemySync][Sounds] cliente escena '{_clientScene}': reproducidos={_played} silenciados={_suppressed} fallidos={_failed} loopsCaducados={_loopTimeouts}");
        _clientScene = scene;
        StopAllLoops();
        ClientDedupe.Clear();
        _played = _suppressed = _failed = _loopTimeouts = 0;
    }

    private static void StopInstance(FmodInstance inst)
    {
        try
        {
            if (!inst.isValid()) return;
            inst.stop(FMOD.Studio.STOP_MODE.ALLOWFADEOUT);
            inst.release();
        }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:stop"); }
    }

    private static void StopAllLoops()
    {
        foreach (RemoteLoop l in ClientLoops.Values) StopInstance(l.Inst);
        ClientLoops.Clear();
    }

    /// <summary>Session end / disconnect: no remote loop may outlive the session.</summary>
    internal static void ResetAll()
    {
        try
        {
            StopAllLoops();
            HostWatched.Clear();
            HostOut.Clear();
            HostDedupe.Clear();
            ClientDedupe.Clear();
            _hostLoops = 0;
            _puppetBodyDepth = 0;
        }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:ResetAll"); }
    }

    private static void SetPlacement(FmodInstance inst, bool hasPos, Vector2 pos)
    {
        if (!hasPos) return;
        inst.set3DAttributes(FMODUnity.RuntimeUtils.To3DAttributes(new Vector3(pos.x, pos.y, 0f)));
        // 2D enemy events are panned by the game ("Panning" parameter) instead of 3D-positioned.
        if (inst.getParameter("Panning", out FMOD.Studio.ParameterInstance panning) == FMOD.RESULT.OK && panning.isValid())
            panning.setValue(FMODAudioManager.GetPanningValueByPosition(pos));
    }

    /// <summary>Create + place an instance of a received event (path or "{guid}"). Invalid instance on failure.</summary>
    private static FmodInstance CreateRemote(string ev, bool hasPos, Vector2 pos)
    {
        FmodInstance inst = FMODUnity.RuntimeManager.CreateInstance(ev);
        if (inst.isValid()) SetPlacement(inst, hasPos, pos);
        return inst;
    }

    private static void LogPlayed(string ev, string what)
    {
        _played++;
        DashParryDebugLog.LogOnce("EnemySync.soundPlayed." + _clientScene + "." + ev, $"[EnemySync][Sounds] cliente reproduce {what} '{ev}' del anfitrion");
    }

    private static void ApplyEntry(AttackSoundEntry e)
    {
        bool hasPos = (e.Flags & AttackSoundFlags.HasPosition) != 0;
        var pos = new Vector2(e.X, e.Y);
        switch (e.Kind)
        {
            case AttackSoundKind.OneShot:
            {
                if (string.IsNullOrEmpty(e.Event) || !ClientDedupe.Accept(e.Event, hasPos, e.X, e.Y, Time.realtimeSinceStartup)) return;
                FmodInstance inst = CreateRemote(e.Event, hasPos, pos);
                if (!inst.isValid()) { _failed++; return; }
                inst.start();
                inst.release();
                LogPlayed(e.Event, "one-shot");
                return;
            }
            case AttackSoundKind.Sfx:
            case AttackSoundKind.CatalogSfx:
            {
                if (string.IsNullOrEmpty(e.Event) || Core.Audio == null) return;
                if (!ClientDedupe.Accept(e.Event, false, 0f, 0f, Time.realtimeSinceStartup)) return;
                float delay = e.DelayMs / 1000f;
                if (e.Kind == AttackSoundKind.Sfx) Core.Audio.PlaySfx(e.Event, delay);
                else if (delay > 0f) Core.Audio.PlaySfxOnCatalog(e.Event, delay);
                else Core.Audio.PlaySfxOnCatalog(e.Event);
                LogPlayed(e.Event, e.Kind == AttackSoundKind.Sfx ? "sfx" : "sfx de catalogo");
                return;
            }
            case AttackSoundKind.LoopStart:
            {
                if (ClientLoops.TryGetValue(e.LoopId, out RemoteLoop old)) { StopInstance(old.Inst); ClientLoops.Remove(e.LoopId); }
                if (string.IsNullOrEmpty(e.Event) || ClientLoops.Count >= MaxClientLoops) { _failed++; return; }
                FmodInstance inst = CreateRemote(e.Event, hasPos, pos);
                if (!inst.isValid()) { _failed++; return; }
                inst.start();
                ClientLoops[e.LoopId] = new RemoteLoop { Inst = inst, Event = e.Event, LastRecv = Time.unscaledTime };
                LogPlayed(e.Event, "loop");
                return;
            }
            case AttackSoundKind.LoopMove:
            {
                if (!ClientLoops.TryGetValue(e.LoopId, out RemoteLoop l)) return;
                l.LastRecv = Time.unscaledTime;
                SetPlacement(l.Inst, hasPos, pos);
                return;
            }
            case AttackSoundKind.LoopStop:
            {
                if (!ClientLoops.TryGetValue(e.LoopId, out RemoteLoop l)) return;
                StopInstance(l.Inst);
                ClientLoops.Remove(e.LoopId);
                return;
            }
        }
    }

    internal static void Apply(AttackSoundData d)
    {
        if (!ClientActive || d == null || d.Entries == null) return;
        if (d.SceneHash != EnemySyncRegistry.SceneHash16()) return;
        ClientResetIfSceneChanged();
        _applyingRemote = true;
        try
        {
            for (int i = 0; i < d.Entries.Length; i++)
            {
                AttackSoundEntry e = d.Entries[i];
                if (e == null) continue;
                try { ApplyEntry(e); }
                catch (Exception ex)
                {
                    _failed++;
                    DashParryDebugLog.LogOnce("EnemySync.soundApplyFail." + _clientScene + "." + e.Event,
                        $"[EnemySync][Sounds] cliente no pudo reproducir '{e.Event}': {ex.Message}", true);
                }
            }
        }
        finally { _applyingRemote = false; }
    }

    /// <summary>Client, every frame: scene change and keep-alive timeout of remote loops.</summary>
    internal static void ClientTick()
    {
        if (!ClientActive) return;
        try
        {
            ClientResetIfSceneChanged();
            if (ClientLoops.Count == 0) return;
            float now = Time.unscaledTime;
            List<ushort> dead = null;
            foreach (var kv in ClientLoops)
            {
                bool valid;
                try { valid = kv.Value.Inst.isValid(); } catch { valid = false; }
                if (valid && now - kv.Value.LastRecv <= ClientLoopTimeout) continue;
                (dead ?? (dead = new List<ushort>())).Add(kv.Key);
            }
            if (dead == null) return;
            foreach (ushort id in dead)
            {
                RemoteLoop l = ClientLoops[id];
                _loopTimeouts++;
                DashParryDebugLog.LogOnce("EnemySync.soundLoopTimeout." + _clientScene + "." + l.Event,
                    $"[EnemySync][Sounds] cliente: loop '{l.Event}' id={id} sin noticias del anfitrion {ClientLoopTimeout}s, se detiene");
                StopInstance(l.Inst);
                ClientLoops.Remove(id);
            }
        }
        catch (Exception ex)
        {
            DashParryDebugLog.LogOnce("EnemySync.soundClientFail." + _clientScene, $"[EnemySync][Sounds] client tick failed: {ex}", true);
        }
    }

    private static void LogSuppressed(string ev)
    {
        _suppressed++;
        DashParryDebugLog.LogOnce("EnemySync.soundSuppressed." + _clientScene + "." + ev,
            $"[EnemySync][Sounds] cliente silencia sonido local '{ev}'; se usa el del anfitrion");
    }

    // ------------------------------------------------------------------ hook entry points

    /// <summary>Direct one-shot APIs. Returns false to skip the original (client-side local duplicate).</summary>
    internal static bool OnDirectOneShot(byte kind, string ev, bool hasPos, Vector3 pos, float delay)
    {
        bool host = HostActive;
        if (!host && !ClientActive) return true;
        if (!IsMirroredSound()) return true;
        if (host)
        {
            HostQueueOneShot(kind, ev, hasPos && HasPos(pos), new Vector2(pos.x, pos.y), delay);
            return true;
        }
        ClientResetIfSceneChanged();
        LogSuppressed(ev);
        return false;
    }

    internal static bool OnDirectOneShot(Guid guid, Vector3 pos)
    {
        bool host = HostActive;
        if (!host && !ClientActive) return true;
        if (!IsMirroredSound()) return true;
        string ev = EventName(guid);
        if (host)
        {
            HostQueueOneShot(AttackSoundKind.OneShot, ev, HasPos(pos), new Vector2(pos.x, pos.y), 0f);
            return true;
        }
        ClientResetIfSceneChanged();
        LogSuppressed(ev);
        return false;
    }

    /// <summary>CreateEvent / CreateCatalogEvent result: host watches it, client mutes its local copy.</summary>
    internal static void OnInstanceCreated(FmodInstance inst, Vector3 pos)
    {
        bool host = HostActive;
        if (!host && !ClientActive) return;
        if (!inst.isValid() || !IsMirroredSound()) return;
        if (host)
        {
            HostWatch(inst, pos);
            return;
        }
        // Muted rather than invalidated: callers keep a valid instance (start / stop / release still work).
        inst.setVolume(0f);
        ClientResetIfSceneChanged();
        LogSuppressed(EventName(inst));
    }

    // ------------------------------------------------------------------ patches (all public methods in the real game)

    [HarmonyPatch]
    private static class PlayOneShotGuidPatch
    {
        private static MethodBase _target;

        private static bool Prepare()
        {
            _target = Reflect.Method(typeof(FMODAudioManager), "PlayOneShot", new[] { typeof(Guid), typeof(Vector3) });
            return _target != null;
        }

        private static MethodBase TargetMethod() => _target;

        private static bool Prefix(Guid __0, Vector3 __1)
        {
            try { return OnDirectOneShot(__0, __1); }
            catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:PlayOneShot"); return true; }
        }
    }

    [HarmonyPatch]
    private static class EventOneShotPannedPatch
    {
        private static MethodBase _target;

        private static bool Prepare()
        {
            _target = Reflect.Method(typeof(FMODAudioManager), "EventOneShotPanned", new[] { typeof(string), typeof(Vector3) });
            return _target != null;
        }

        private static MethodBase TargetMethod() => _target;

        private static bool Prefix(string __0, Vector3 __1)
        {
            try { return OnDirectOneShot(AttackSoundKind.OneShot, __0, true, __1, 0f); }
            catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:EventOneShotPanned"); return true; }
        }
    }

    [HarmonyPatch]
    private static class EventOneShotPannedOutPatch
    {
        private static MethodBase _target;

        private static bool Prepare()
        {
            _target = Reflect.Method(typeof(FMODAudioManager), "EventOneShotPanned",
                new[] { typeof(string), typeof(Vector3), typeof(FmodInstance).MakeByRefType() });
            return _target != null;
        }

        private static MethodBase TargetMethod() => _target;

        private static bool Prefix(string __0, Vector3 __1, ref FmodInstance __2)
        {
            try
            {
                if (OnDirectOneShot(AttackSoundKind.OneShot, __0, true, __1, 0f)) return true;
                __2 = default(FmodInstance); // skipped: the out instance stays invalid (stop / release on it are no-ops)
                return false;
            }
            catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:EventOneShotPannedOut"); return true; }
        }
    }

    [HarmonyPatch]
    private static class PlaySfxPatch
    {
        private static MethodBase _target;

        private static bool Prepare()
        {
            _target = Reflect.Method(typeof(FMODAudioManager), "PlaySfx", new[] { typeof(string), typeof(float) });
            return _target != null;
        }

        private static MethodBase TargetMethod() => _target;

        private static bool Prefix(string __0, float __1)
        {
            try { return OnDirectOneShot(AttackSoundKind.Sfx, __0, false, Vector3.zero, __1); }
            catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:PlaySfx"); return true; }
        }
    }

    [HarmonyPatch]
    private static class PlaySfxOnCatalogPatch
    {
        private static MethodBase _target;

        private static bool Prepare()
        {
            _target = Reflect.Method(typeof(FMODAudioManager), "PlaySfxOnCatalog", new[] { typeof(string) });
            return _target != null;
        }

        private static MethodBase TargetMethod() => _target;

        private static bool Prefix(string __0)
        {
            try { return OnDirectOneShot(AttackSoundKind.CatalogSfx, __0, false, Vector3.zero, 0f); }
            catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:PlaySfxOnCatalog"); return true; }
        }
    }

    [HarmonyPatch]
    private static class PlaySfxOnCatalogDelayPatch
    {
        private static MethodBase _target;

        private static bool Prepare()
        {
            _target = Reflect.Method(typeof(FMODAudioManager), "PlaySfxOnCatalog", new[] { typeof(string), typeof(float) });
            return _target != null;
        }

        private static MethodBase TargetMethod() => _target;

        private static bool Prefix(string __0, float __1)
        {
            try { return OnDirectOneShot(AttackSoundKind.CatalogSfx, __0, false, Vector3.zero, __1); }
            catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:PlaySfxOnCatalogDelay"); return true; }
        }
    }

    [HarmonyPatch]
    private static class CreateEventPatch
    {
        private static MethodBase _target;

        private static bool Prepare()
        {
            _target = Reflect.Method(typeof(FMODAudioManager), "CreateEvent", new[] { typeof(string), typeof(Vector3) });
            return _target != null;
        }

        private static MethodBase TargetMethod() => _target;

        private static void Postfix(Vector3 __1, FmodInstance __result)
        {
            try { OnInstanceCreated(__result, __1); }
            catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:CreateEvent"); }
        }
    }

    [HarmonyPatch]
    private static class CreateCatalogEventPatch
    {
        private static MethodBase _target;

        private static bool Prepare()
        {
            _target = Reflect.Method(typeof(FMODAudioManager), "CreateCatalogEvent", new[] { typeof(string), typeof(Vector3) });
            return _target != null;
        }

        private static MethodBase TargetMethod() => _target;

        private static void Postfix(Vector3 __1, FmodInstance __result)
        {
            try { OnInstanceCreated(__result, __1); }
            catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:CreateCatalogEvent"); }
        }
    }

    /// <summary>EntityAudio body sounds of synced enemies stay local: marks the call as puppet-body context.</summary>
    [HarmonyPatch]
    private static class EntityAudioContextPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            MethodBase oneShot = Reflect.Method(typeof(EntityAudio), "PlayOneShotEvent");
            if (oneShot != null) yield return oneShot;
            MethodBase play = Reflect.Method(typeof(EntityAudio), "PlayEvent");
            if (play != null) yield return play;
        }

        private static void Prefix(EntityAudio __instance, out bool __state)
        {
            __state = false;
            try { EnterEntityAudio(__instance, out __state); }
            catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacksAudio.cs:EntityAudioEnter"); }
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            ExitEntityAudio(__state);
            return __exception;
        }
    }
}
