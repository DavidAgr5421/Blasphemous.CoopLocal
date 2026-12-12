using System;
using System.Text;
using Steamworks;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Lag diagnostics for online sessions: one "[NetDiag]" line every <see cref="Period"/> seconds (host and client),
/// plus one "[NetDiag] relay ..." line per peer. Counters are plain ints/floats fed from the send, receive and
/// interpolation paths; nothing allocates per packet (the percentile sort runs once per window on a fixed buffer).
/// </summary>
internal static class CoopNetDiag
{
    internal const float Period = 10f;
    private const int Channels = 3; // CHANNEL_RELIABLE, CHANNEL_INPUT, CHANNEL_STATE
    private const byte EnemyStateType = (byte)CoopPacketType.EnemyState;
    private const float PlayerInterpDelayMs = 100f;  // CoopClientWorldSync.PlayerInterpDelay
    private const float EnemyInterpDelayMs = 120f;   // CoopEnemyPuppet.InterpDelay
    private const float HostInterpDelayMs = 50f;     // CoopClientMovement.HostInterpDelay
    /// <summary>A player puppet is starved only when its newest snapshot is older than the render delay plus this gap (seconds).</summary>
    internal const double PlayerStarveGap = 1.0 / 30.0; // one state packet period at 30 Hz
    private const int GapRingSize = 256;
    /// <summary>Scene-sync ticks slower than this (ms) are logged, at most once per SlowTickLogPeriod seconds.</summary>
    private const float SlowTickMs = 3f;
    private const float SlowTickLogPeriod = 10f;

    private static float windowStart = -1f;
    private static float frameCount;
    private static float maxFrameMs;
    private static readonly StringBuilder line = new StringBuilder(480);

    private static readonly int[] sentByChannel = new int[Channels];
    private static readonly int[] recvByChannel = new int[Channels];
    private static readonly int[] sendFailByChannel = new int[Channels];
    private static readonly int[] maxPktByChannel = new int[Channels];
    private static int enemySent;
    private static int enemyRecv;

    private static int worldRecv;
    private static float lastWorldAt = -1f;
    private static float worldGapSum;
    private static float worldGapMax;
    private static int worldGapCount;
    private static readonly float[] gapRingMs = new float[GapRingSize];
    private static readonly float[] gapSortMs = new float[GapRingSize];
    private static int gapRingCount;
    private static int gapRingNext;
    private static bool seqHas;
    private static ushort seqLast;
    private static int seqGaps;
    private static int seqOutOfOrder;
    private static int seqDup;

    private static readonly int[] ownStateBySlot = new int[4];
    private static readonly int[] correctionByReason = new int[16];
    private static int correctionTotal;

    private static int playerUnderruns;   // player puppets (client) and remote players (host) that ran out of snapshots
    private static int hostBroadcasts;    // WorldState broadcasts sent by the host

    private static int hitTxEnemy;        // host: HitEvents sent for enemies
    private static int hitTxPlayer;       // host: HitEvents sent for players
    private static int hitTxEnemyByHost;  // host: enemy HitEvents whose attacker is the host's P1
    private static int hitTxEnemyByGuest; // host: enemy HitEvents whose attacker is a guest penitent
    private static int hitRx;             // client: HitEvents received
    private static int hitApplied;        // client: HitEvents applied without a missing target or exception
    private static int hitFailed;         // client: unknown enemy net id / slot, or an exception while applying
    private static int hitNoFlashTarget;  // client: a hit found nothing to blink
    private static int animForced;        // client: snapshot anim replayed because of a host hit (even when unchanged)
    private static int swingCount;        // client: local Penitent attack windows opened (one per swing)
    private static int localHitCount;     // client: local sword contacts with a puppet (CoopLocalHitFeedback)
    private static int hitDedupedCount;   // client: host HitEvents whose blink was skipped (local hit within 0.25 s)

    private static float sceneTickMaxMs;
    private static float lastSlowTickLog = -1000f;

    private static float pingSentAt = -1f;
    private static float clientRttMs = -1f;

    // ---------------------------------------------------------------- feeds

    /// <summary>A P2P packet was accepted by SendP2PPacket.</summary>
    internal static void OnSend(int channel, byte type, int bytes)
    {
        if ((uint)channel < Channels)
        {
            sentByChannel[channel]++;
            if (bytes > maxPktByChannel[channel]) maxPktByChannel[channel] = bytes;
        }
        if (type == EnemyStateType) enemySent++;
    }

    /// <summary>SendP2PPacket returned false (Steam refused the packet).</summary>
    internal static void OnSendFail(int channel)
    {
        if ((uint)channel < Channels) sendFailByChannel[channel]++;
    }

    internal static void OnRecv(int channel, byte type)
    {
        if ((uint)channel < Channels) recvByChannel[channel]++;
        if (type == EnemyStateType) enemyRecv++;
    }

    /// <summary>Client: one WorldState packet arrived (gap measured between consecutive packets; sequence checked).</summary>
    internal static void OnWorldState(ushort seq)
    {
        float now = Time.unscaledTime;
        if (lastWorldAt >= 0f)
        {
            float gap = now - lastWorldAt;
            worldGapSum += gap;
            if (gap > worldGapMax) worldGapMax = gap;
            worldGapCount++;
            gapRingMs[gapRingNext] = gap * 1000f;
            gapRingNext = (gapRingNext + 1) % GapRingSize;
            if (gapRingCount < GapRingSize) gapRingCount++;
        }
        lastWorldAt = now;
        worldRecv++;

        // Sequence: unsigned 16-bit wrap arithmetic. A jump of 0x8000 or more backwards is reordering (not counted as a gap).
        if (!seqHas)
        {
            seqHas = true;
            seqLast = seq;
            return;
        }
        ushort d = unchecked((ushort)(seq - seqLast));
        if (d == 0) seqDup++;
        else if (d < 0x8000)
        {
            if (d > 1) seqGaps += d - 1;
            seqLast = seq;
        }
        else seqOutOfOrder++;
    }

    /// <summary>Host: ClientOwnState received for a slot.</summary>
    internal static void OnOwnState(int slot)
    {
        if ((uint)slot < ownStateBySlot.Length) ownStateBySlot[slot]++;
    }

    /// <summary>Host: a ClientCorrection was sent for the given reason.</summary>
    internal static void OnCorrection(byte reason)
    {
        correctionByReason[reason < correctionByReason.Length ? reason : correctionByReason.Length - 1]++;
        correctionTotal++;
    }

    /// <summary>A player's interpolation buffer ran dry (one call per starvation episode, not per frame).</summary>
    internal static void OnPlayerUnderrun() => playerUnderruns++;

    /// <summary>Host: one WorldState broadcast was sent.</summary>
    internal static void OnHostBroadcast() => hostBroadcasts++;

    internal static void OnHitTx(bool enemy)
    {
        if (enemy) hitTxEnemy++;
        else hitTxPlayer++;
    }

    /// <summary>Host: an enemy HitEvent was sent; bySource tells whether a guest penitent dealt it.</summary>
    internal static void OnEnemyHitTxBySource(bool byGuest)
    {
        if (byGuest) hitTxEnemyByGuest++;
        else hitTxEnemyByHost++;
    }

    internal static void OnHitRx() => hitRx++;
    internal static void OnHitApplied() => hitApplied++;
    internal static void OnHitFailed() => hitFailed++;
    internal static void OnHitNoFlashTarget() => hitNoFlashTarget++;
    internal static void OnAnimForced() => animForced++;
    internal static void OnSwing() => swingCount++;
    internal static void OnLocalHit() => localHitCount++;
    internal static void OnHitDeduped() => hitDedupedCount++;

    /// <summary>
    /// Duration of one scene-sync tick (host HostTick or client pending TryApply), in ms.
    /// Logs a line when it is slow, rate-limited to one line per <see cref="SlowTickLogPeriod"/> seconds.
    /// </summary>
    internal static void OnSceneTick(string name, float ms)
    {
        if (ms > sceneTickMaxMs) sceneTickMaxMs = ms;
        if (ms <= SlowTickMs) return;
        float now = Time.unscaledTime;
        if (now - lastSlowTickLog < SlowTickLogPeriod) return;
        lastSlowTickLog = now;
        Log("[NetDiag] slow tick " + name + " " + ms.ToString("F2") + " ms");
    }

    internal static void OnPingSent() => pingSentAt = Time.realtimeSinceStartup;

    /// <summary>Client: Pong received; smoothed RTT from the last Ping (stamped with Time.realtimeSinceStartup).</summary>
    internal static void OnPong()
    {
        if (pingSentAt < 0f) return;
        float rtt = (Time.realtimeSinceStartup - pingSentAt) * 1000f;
        pingSentAt = -1f;
        clientRttMs = clientRttMs < 0f ? rtt : clientRttMs * 0.8f + rtt * 0.2f;
    }

    // ---------------------------------------------------------------- output

    /// <summary>Called every frame from CoopNetworkManager.Update; logs once per window while online.</summary>
    internal static void Tick()
    {
        frameCount++;
        float frameMs = Time.unscaledDeltaTime * 1000f;
        if (frameMs > maxFrameMs) maxFrameMs = frameMs;

        float now = Time.unscaledTime;
        bool host = CoopNetworkManager.IsOnlineHost;
        bool client = !host && CoopNetworkManager.IsOnlineClient;

        if (!host && !client)
        {
            Reset(now);
            seqHas = false; // the next session starts a fresh sequence
            return;
        }
        if (windowStart < 0f) { Reset(now); return; }
        float elapsed = now - windowStart;
        if (elapsed < Period) return;

        Emit(host, elapsed);
        EmitRelay(host);
        Reset(now);
    }

    private static void Emit(bool host, float elapsed)
    {
        float inv = elapsed > 0f ? 1f / elapsed : 0f;
        line.Length = 0;
        line.Append("[NetDiag] ").Append(host ? "host" : "client");
        line.Append(" fps=").Append((frameCount * inv).ToString("F1"));
        line.Append(" maxFrame=").Append(maxFrameMs.ToString("F1")).Append("ms");
        line.Append(" rtt=");
        if (host)
        {
            line.Append(CoopNetworkManager.DiagHostRttMs()).Append("ms(max)");
        }
        else
        {
            line.Append(clientRttMs < 0f ? "n/a" : ((int)clientRttMs).ToString() + "ms");
        }
        line.Append(" rttSrc=realtime pump=Update");

        line.Append(" tx/s[rel=").Append((sentByChannel[0] * inv).ToString("F0"))
            .Append(" in=").Append((sentByChannel[1] * inv).ToString("F0"))
            .Append(" st=").Append((sentByChannel[2] * inv).ToString("F0"))
            .Append(" enemy=").Append((enemySent * inv).ToString("F0")).Append(']');
        line.Append(" rx/s[rel=").Append((recvByChannel[0] * inv).ToString("F0"))
            .Append(" in=").Append((recvByChannel[1] * inv).ToString("F0"))
            .Append(" st=").Append((recvByChannel[2] * inv).ToString("F0"))
            .Append(" enemy=").Append((enemyRecv * inv).ToString("F0")).Append(']');
        line.Append(" sendFail[").Append(sendFailByChannel[0]).Append(' ').Append(sendFailByChannel[1]).Append(' ').Append(sendFailByChannel[2])
            .Append("] maxPkt[").Append(maxPktByChannel[0]).Append(' ').Append(maxPktByChannel[1]).Append(' ').Append(maxPktByChannel[2]).Append(']');
        line.Append(" sceneTick max=").Append(sceneTickMaxMs.ToString("F2")).Append("ms");

        if (!host)
        {
            line.Append(" world/s=").Append((worldRecv * inv).ToString("F1"));
            AppendGapPercentiles();
            line.Append(" seq gap=").Append(seqGaps).Append(" ooo=").Append(seqOutOfOrder).Append(" dup=").Append(seqDup);

            int depthSum = 0, depthN = 0, depthMax = 0;
            CoopClientWorldSync.Instance?.DiagBufferDepth(ref depthSum, ref depthN, ref depthMax);
            line.Append(" buf avg=").Append(depthN > 0 ? ((float)depthSum / depthN).ToString("F1") : "0")
                .Append(" max=").Append(depthMax);
            line.Append(" hit rx=").Append(hitRx).Append(" ok=").Append(hitApplied).Append(" fail=").Append(hitFailed)
                .Append(" noFlash=").Append(hitNoFlashTarget).Append(" animForce=").Append(animForced);
            line.Append(" swing=").Append(swingCount).Append(" localHit=").Append(localHitCount)
                .Append(" hitDeduped=").Append(hitDedupedCount);
        }
        else
        {
            line.Append(" bcast/s=").Append((hostBroadcasts * inv).ToString("F1"));
            line.Append(" ownState/s[");
            for (int s = 1; s < ownStateBySlot.Length; s++)
            {
                if (s > 1) line.Append(' ');
                line.Append('P').Append(s).Append('=').Append((ownStateBySlot[s] * inv).ToString("F1"));
            }
            line.Append(']');
            line.Append(" hit tx enemy=").Append(hitTxEnemy)
                .Append(" byHost=").Append(hitTxEnemyByHost).Append(" byGuest=").Append(hitTxEnemyByGuest)
                .Append(" player=").Append(hitTxPlayer);
        }

        line.Append(" underrun/s=").Append((playerUnderruns * inv).ToString("F2"));
        float pDelayMs = host ? PlayerInterpDelayMs : CoopClientWorldSync.CurrentPlayerInterpDelay * 1000f;
        float eDelayMs = host ? EnemyInterpDelayMs : EnemySyncClient.CurrentEnemyInterpDelay * 1000f;
        line.Append(" delay p=").Append(pDelayMs.ToString("F0")).Append(" e=").Append(eDelayMs.ToString("F0"))
            .Append(" move=").Append(HostInterpDelayMs);

        if (host)
        {
            line.Append(" corr=").Append(correctionTotal);
            for (int r = 0; r < correctionByReason.Length; r++)
                if (correctionByReason[r] > 0) line.Append(" r").Append(r).Append('=').Append(correctionByReason[r]);
        }

        Log(line.ToString());
    }

    /// <summary>p50 / p95 of the inter-arrival gaps in this window (fixed ring, sorted once per window).</summary>
    private static void AppendGapPercentiles()
    {
        int n = gapRingCount;
        if (n == 0) return;
        Array.Copy(gapRingMs, gapSortMs, n);
        Array.Sort(gapSortMs, 0, n);
        line.Append(" gap p50=").Append(gapSortMs[n / 2].ToString("F0"))
            .Append(" p95=").Append(gapSortMs[(int)((n - 1) * 0.95f)].ToString("F0"))
            .Append(" max=").Append((worldGapMax * 1000f).ToString("F0")).Append("ms");
    }

    /// <summary>
    /// One line per P2P peer: whether the connection is relayed (Steam relay fallback), the queued send backlog,
    /// and whether the remote address is public. Addresses are never logged.
    /// </summary>
    private static void EmitRelay(bool host)
    {
        if (!SteamManager.Initialized) return;
        if (host)
        {
            int index = 0;
            foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds()) EmitRelayFor(++index, id);
        }
        else if (CoopLobbyManager.HostSteamId != CSteamID.Nil)
        {
            EmitRelayFor(1, CoopLobbyManager.HostSteamId);
        }
    }

    private static void EmitRelayFor(int peerIndex, CSteamID id)
    {
        P2PSessionState_t s;
        if (!SteamNetworking.GetP2PSessionState(id, out s))
        {
            Log("[NetDiag] relay peer=" + peerIndex + " no session state");
            return;
        }
        string ip = s.m_nRemoteIP == 0 ? "none" : (IsPrivateIPv4(s.m_nRemoteIP) ? "private" : "public");
        Log("[NetDiag] relay peer=" + peerIndex
            + " relay=" + Convert.ToInt32(s.m_bUsingRelay)
            + " q=" + s.m_nPacketsQueuedForSend + "/" + s.m_nBytesQueuedForSend + "B"
            + " ip=" + ip);
    }

    /// <summary>Loopback, RFC 1918 and link-local IPv4, reading the first octet from the high byte.</summary>
    private static bool IsPrivateIPv4(uint ip)
    {
        uint a = ip >> 24;
        uint b = (ip >> 16) & 0xFF;
        return a == 10 || a == 127 || (a == 172 && b >= 16 && b <= 31) || (a == 192 && b == 168) || (a == 169 && b == 254);
    }

    private static void Log(string msg)
    {
        try
        {
            Blasphemous.ModdingAPI.ModLog.Info(msg, Main.CoopLocal);
        }
        catch (System.Exception e)
        {
            SwallowedExceptions.Report(e, "CoopNetDiag.emit");
        }
    }

    private static void Reset(float now)
    {
        windowStart = now;
        frameCount = 0f;
        maxFrameMs = 0f;
        System.Array.Clear(sentByChannel, 0, sentByChannel.Length);
        System.Array.Clear(recvByChannel, 0, recvByChannel.Length);
        System.Array.Clear(sendFailByChannel, 0, sendFailByChannel.Length);
        System.Array.Clear(maxPktByChannel, 0, maxPktByChannel.Length);
        System.Array.Clear(ownStateBySlot, 0, ownStateBySlot.Length);
        System.Array.Clear(correctionByReason, 0, correctionByReason.Length);
        enemySent = 0;
        enemyRecv = 0;
        worldRecv = 0;
        worldGapSum = 0f;
        worldGapMax = 0f;
        worldGapCount = 0;
        gapRingCount = 0;
        gapRingNext = 0;
        seqGaps = 0;
        seqOutOfOrder = 0;
        seqDup = 0;
        correctionTotal = 0;
        playerUnderruns = 0;
        hostBroadcasts = 0;
        hitTxEnemy = 0;
        hitTxPlayer = 0;
        hitTxEnemyByHost = 0;
        hitTxEnemyByGuest = 0;
        hitRx = 0;
        hitApplied = 0;
        hitFailed = 0;
        hitNoFlashTarget = 0;
        animForced = 0;
        swingCount = 0;
        localHitCount = 0;
        hitDedupedCount = 0;
        sceneTickMaxMs = 0f;
    }
}
