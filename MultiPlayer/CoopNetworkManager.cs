using System;
using System.Collections.Generic;
using Steamworks;
using UnityEngine;
using Framework.Managers;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Gestor principal de red P2P a través de Steamworks.
/// Controla el ciclo de vida de los paquetes (Canales 0, 1 y 2), el handshake de conexión,
/// la transmisión continua de inputs a 60Hz y la replicación del estado del mundo a 30Hz.
/// </summary>
public class CoopNetworkManager : MonoBehaviour
{
    private static CoopNetworkManager _instance;
    // Set on application quit: Steamworks is being torn down, so no further Steam calls (SteamManager re-init or P2P sends).
    private static bool _quitting;
    public static CoopNetworkManager Instance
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

    public const int CHANNEL_RELIABLE = 0; // Handshake, Cambio de Escena, Desconexión
    public const int CHANNEL_INPUT    = 1; // Transmisión de Inputs de Clientes (60Hz)
    public const int CHANNEL_STATE    = 2; // Replicación de Estado del Mundo (30Hz)

    /// <summary>Puestos del anfitrión que controla ESTE cliente (uno por jugador local; 1 a 3).</summary>
    public static int[] LocalAssignedSlots = new int[] { 1 };
    /// <summary>Primer puesto asignado a este cliente (jugador principal / el que sigue la cámara y el HUD).</summary>
    public static int LocalAssignedSlot
    {
        get { return LocalAssignedSlots != null && LocalAssignedSlots.Length > 0 ? LocalAssignedSlots[0] : 1; }
        set { LocalAssignedSlots = new int[] { value }; }
    }
    public static bool IsLocalSlot(int slot)
    {
        if (LocalAssignedSlots == null) return false;
        for (int i = 0; i < LocalAssignedSlots.Length; i++) if (LocalAssignedSlots[i] == slot) return true;
        return false;
    }
    public static bool IsOnlineClient => CoopLobbyManager.State == LobbyConnectionState.Connected && !CoopLobbyManager.IsHost;
    /// <summary>Partida online en marcha (anfitrión con sala abierta o cliente conectado): los menús no pausan el juego.</summary>
    public static bool IsOnlineActive => IsOnlineHost || IsOnlineClient;
    public static bool IsOnlineHost => CoopLobbyManager.State == LobbyConnectionState.Hosting;

    // --- Sesiones de Clientes Conectados (Solo Anfitrión) ---
    /// <summary>Un cliente conectado. Puede controlar varios puestos (<see cref="Slots"/>), uno por jugador local suyo.</summary>
    public class RemoteClientSession
    {
        public CSteamID SteamId;
        public List<int> Slots = new List<int>();
        public float LastPacketTime;
        /// <summary>Slots whose label color was preset by the host (RemoteSteam reserved before the guest joined): the guest cannot change it.</summary>
        public HashSet<int> HostColorSlots = new HashSet<int>();
        /// <summary>OnlineLocalDevice (byte) each of the client's slots plays with (handshake / cosmetics updates).</summary>
        public Dictionary<int, byte> SlotDevices = new Dictionary<int, byte>();
        /// <summary>Round-trip time in ms measured by the host (RttPing / RttPong): median of the last accepted samples, -1 until the first one.</summary>
        public int PingMs = -1;
        /// <summary>Probes sent to this client and not answered yet (sequence, host send ms), oldest first.</summary>
        public readonly List<KeyValuePair<uint, uint>> PendingRttProbes = new List<KeyValuePair<uint, uint>>();
        /// <summary>Last accepted RTT samples in ms (see CoopRttCodec.SampleWindow).</summary>
        public readonly List<int> RttSamples = new List<int>();
        /// <summary>Order in which this PC joined the session (1 = first client PC); shown in the players list.</summary>
        public byte PcIndex;
        /// <summary>Slot whose position the client owns (client-side movement honoured for this client), -1 = none.</summary>
        public int ClientMoveSlot = -1;
        /// <summary>Primer puesto del cliente (compatibilidad con código que asume un puesto por cliente).</summary>
        public int SlotIndex { get { return Slots.Count > 0 ? Slots[0] : -1; } }
    }

    /// <summary>Estado de entrada de UN puesto remoto (cada jugador de un cliente tiene el suyo).</summary>
    public class RemoteSlotInput
    {
        public ushort LastSequence;
        public float LastPacketTime;
        public CoopButtonFlags PrevButtons;
        public CoopButtonFlags CurrentButtons;
        public CoopButtonFlags ButtonsDown;
        // Pulsaciones recibidas desde el ultimo fotograma del host (el cliente envia a 60 Hz sin fiabilidad: si llegan dos
        // paquetes entre dos fotogramas, un pulso de 1 fotograma se perdia al sobrescribir CurrentButtons).
        public CoopButtonFlags PendingDown;
        public CoopButtonFlags ButtonsUp;
        public float AxisX;
        public float AxisY;
    }

    private static readonly Dictionary<ulong, RemoteClientSession> connectedClients = new Dictionary<ulong, RemoteClientSession>();
    private static readonly RemoteClientSession[] slotClients = new RemoteClientSession[4];
    private static readonly RemoteSlotInput[] slotInputs = new RemoteSlotInput[4];

    // Buffer reusable para recibir paquetes de Steam
    private readonly byte[] receiveBuffer = new byte[4096];

    // Temporizadores
    private ushort localInputSequence = 0;
    private ushort hostWorldSequence = 0;
    private float nextWorldBroadcastTime = 0f;
    private float nextClientPingTime = 0f;
    private float lastClientReceivedTime = 0f;
    private float nextHostSessionTick = 0f;
    private uint rttSequence = 0;
    private static byte nextPcIndex = 1;

    /// <summary>Client: the host accepted this PC's handshake (its players have host slots). Input is streamed only then.</summary>
    internal static bool HandshakeAccepted { get; private set; }

    private const float HostSessionTickSeconds = 1f;

    private static uint NowMs() { return (uint)(Time.realtimeSinceStartup * 1000f); }

    /// <summary>Converts a Stopwatch tick delta to milliseconds (no allocation).</summary>
    internal static float TicksToMs(long ticks) { return ticks * 1000f / System.Diagnostics.Stopwatch.Frequency; }

    public static void Initialize()
    {
        if (_instance != null) return;

        GameObject go = new GameObject("CoopNetworkManager");
        UnityEngine.Object.DontDestroyOnLoad(go);
        _instance = go.AddComponent<CoopNetworkManager>();
    }

    private void Awake()
    {
        _instance = this;
        if (GetComponent<CoopClientMovement>() == null) gameObject.AddComponent<CoopClientMovement>();
    }

    private void Update()
    {
        ApplyRunInBackground();
        if (_quitting || !SteamManager.Initialized) return;
        CoopNetDiag.Tick();

        // 1. Procesar paquetes entrantes en todos los canales
        ProcessIncomingPackets();

        // 2. Lógica del Anfitrión: actualizar transiciones de botones y difundir estado
        if (IsOnlineHost)
        {
            UpdateHostInputTransitions();
            CheckClientTimeouts();

            // Once per second: free online slots in the Steam lobby data, RTT probes and the session roster.
            if (Time.unscaledTime >= nextHostSessionTick)
            {
                nextHostSessionTick = Time.unscaledTime + HostSessionTickSeconds;
                HostSessionTick();
            }

            if (Time.unscaledTime >= nextWorldBroadcastTime && connectedClients.Count > 0)
            {
                // 30Hz accumulator: keeps the cadence exact instead of quantizing to every 2nd frame at ~45 fps.
                const float worldInterval = 1f / 30f;
                nextWorldBroadcastTime += worldInterval;
                if (Time.unscaledTime - nextWorldBroadcastTime > worldInterval) nextWorldBroadcastTime = Time.unscaledTime;
                BroadcastWorldState();
                CoopNetDiag.OnHostBroadcast();
            }

            if (connectedClients.Count > 0)
            {
                EnemySyncHost.Tick();
                EnemySyncWorld.HostTick();
                long sceneStart = System.Diagnostics.Stopwatch.GetTimestamp();
                CoopSceneStateSync.HostTick();
                CoopNetDiag.OnSceneTick("CoopSceneStateSync", TicksToMs(System.Diagnostics.Stopwatch.GetTimestamp() - sceneStart));
            }
        }
        // 3. Lógica del Cliente: enviar inputs locales hacia el anfitrión a 60Hz
        else if (IsOnlineClient)
        {
            // Timeout de host: sin ningún Pong/WorldState/SceneChange durante 8s
            if (lastClientReceivedTime > 0f && Time.unscaledTime - lastClientReceivedTime > 8f)
            {
                if (Main.CoopLocal != null)
                {
                    Blasphemous.ModdingAPI.ModLog.Error("[CoopNetwork] Sin respuesta del anfitrión durante 8s; cerrando sesión local.", Main.CoopLocal);
                }
                HandleHostDisconnect();
                return;
            }

            EnemySyncWorld.ClientSafetyTick();
            EnemySyncDynamic.ClientTick();
            EnemySyncAttacks.ClientTick();
            EnemySyncAttacksAudio.ClientTick();
            if (Input.GetKeyDown(KeyCode.F9)) CycleLocalOnlineDevices();
            // Before the handshake (players still on the customization screen) the host has no slot for this PC yet.
            if (HandshakeAccepted) StreamLocalClientInput();

            if (Time.unscaledTime >= nextClientPingTime)
            {
                nextClientPingTime = Time.unscaledTime + 2.0f;
                SendPingToHost();
            }
        }
    }

    // =========================================================================
    // PROCESAMIENTO DE PAQUETES (RECEPCIÓN)
    // =========================================================================

    private void ProcessIncomingPackets()
    {
        // Leer paquetes en los tres canales
        ReadPacketsOnChannel(CHANNEL_RELIABLE);
        ReadPacketsOnChannel(CHANNEL_INPUT);
        ReadPacketsOnChannel(CHANNEL_STATE);
    }

    private void ReadPacketsOnChannel(int channel)
    {
        uint msgSize;
        while (SteamNetworking.IsP2PPacketAvailable(out msgSize, channel))
        {
            if (msgSize == 0) break;

            byte[] buffer = (msgSize <= receiveBuffer.Length) ? receiveBuffer : new byte[msgSize];
            uint bytesRead;
            CSteamID remoteSteamId;

            if (SteamNetworking.ReadP2PPacket(buffer, (uint)buffer.Length, out bytesRead, out remoteSteamId, channel))
            {
                if (bytesRead > 0)
                {
                    byte[] packetData = new byte[bytesRead];
                    Array.Copy(buffer, 0, packetData, 0, bytesRead);
                    CoopNetDiag.OnRecv(channel, packetData[0]);
                    HandlePacket(remoteSteamId, packetData, channel);
                }
            }
        }
    }

    private void HandlePacket(CSteamID sender, byte[] data, int channel)
    {
        if (data == null || data.Length == 0) return;
        CoopPacketType packetType = (CoopPacketType)data[0];

        try
        {
            switch (packetType)
            {
                case CoopPacketType.HandshakeRequest:
                    if (IsOnlineHost) HandleHandshakeRequest(sender, data);
                    break;

                case CoopPacketType.HandshakeAccept:
                    if (IsOnlineClient) HandleHandshakeAccept(sender, data);
                    break;

                case CoopPacketType.HandshakeReject:
                    if (IsOnlineClient) HandleHandshakeReject(sender, data);
                    break;

                case CoopPacketType.PlayerInput:
                    if (IsOnlineHost) HandlePlayerInput(sender, data);
                    break;

                case CoopPacketType.SceneChange:
                    if (IsOnlineClient) HandleSceneChange(sender, data);
                    break;

                case CoopPacketType.WorldState:
                    if (IsOnlineClient) HandleWorldState(sender, data);
                    break;

                case CoopPacketType.EnemyState:
                    if (IsOnlineClient) HandleEnemyState(sender, data);
                    break;

                case CoopPacketType.EnemyEvent:
                    if (IsOnlineClient) HandleEnemyEvent(sender, data);
                    break;

                case CoopPacketType.EnemyFullSync:
                    if (IsOnlineClient) HandleEnemyFullSync(sender, data);
                    break;

                case CoopPacketType.EnemySpawnClone:
                    if (IsOnlineClient) HandleEnemySpawnClone(sender, data);
                    break;

                case CoopPacketType.EnemySpawnDynamic:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; EnemySyncDynamic.ApplySpawn(EnemyDynamicCodec.Deserialize(data)); }
                    break;

                case CoopPacketType.EnemyBossParts:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; EnemySyncBossParts.Apply(BossPartsCodec.Deserialize(data)); }
                    break;

                case CoopPacketType.AttackSpawn:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; EnemySyncAttacks.ApplySpawn(AttackMirrorCodec.DeserializeSpawn(data)); }
                    break;

                case CoopPacketType.AttackUpdate:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; EnemySyncAttacks.ApplyUpdate(AttackMirrorCodec.DeserializeUpdate(data)); }
                    break;

                case CoopPacketType.AttackDespawn:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; EnemySyncAttacks.ApplyDespawn(AttackMirrorCodec.DeserializeDespawn(data)); }
                    break;

                case CoopPacketType.AttackSound:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; EnemySyncAttacksAudio.Apply(AttackSoundCodec.Deserialize(data)); }
                    break;

                case CoopPacketType.SceneReady:
                    if (IsOnlineHost) HandleSceneReady(sender, data);
                    break;

                case CoopPacketType.FlagChange:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; EnemySyncWorld.ApplyFlagChange(CoopNetworkProtocol.DeserializeFlagChange(data)); }
                    break;

                case CoopPacketType.GateState:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; EnemySyncWorld.ApplyGateState(CoopNetworkProtocol.DeserializeGateState(data)); }
                    break;

                case CoopPacketType.BossEvent:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; EnemySyncWorld.ApplyBossEvent(CoopNetworkProtocol.DeserializeBossEvent(data)); }
                    break;

                case CoopPacketType.SlotInfo:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; CoopOnlineSync.ApplySlotInfo(data); }
                    break;

                case CoopPacketType.SceneState:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; CoopSceneStateSync.Receive(data); }
                    break;

                case CoopPacketType.PrieDieuState:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; CoopOnlineSync.ReceivePrieDieus(data); }
                    break;

                case CoopPacketType.PrieDieuAnim:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; CoopClientPrieKneel.Receive(data); }
                    break;

                case CoopPacketType.PlayerCosmetics:
                    if (IsOnlineHost) HandlePlayerCosmetics(sender, data);
                    break;

                case CoopPacketType.Ping:
                    // Responder Pong en canal confiable
                    SendPacket(sender, CoopNetworkProtocol.SerializeSimple(CoopPacketType.Pong), CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
                    break;

                case CoopPacketType.Pong:
                    lastClientReceivedTime = Time.unscaledTime;
                    CoopNetDiag.OnPong();
                    break;

                case CoopPacketType.RttPing:
                    if (IsOnlineClient)
                    {
                        lastClientReceivedTime = Time.unscaledTime;
                        byte[] pong = CoopRttCodec.PongFor(data);
                        if (pong != null) SendPacket(sender, pong, CHANNEL_RELIABLE, EP2PSend.k_EP2PSendUnreliableNoDelay);
                    }
                    break;

                case CoopPacketType.RttPong:
                    if (IsOnlineHost) HandleRttPong(sender, data);
                    break;

                case CoopPacketType.SessionRoster:
                    if (IsOnlineClient) { lastClientReceivedTime = Time.unscaledTime; CoopSessionRosterState.Set(CoopRosterCodec.Deserialize(data)); }
                    break;

                case CoopPacketType.HitEvent:
                    if (IsOnlineClient && HitEventCodec.TryDeserialize(data, out HitEventData hitEvent))
                    {
                        lastClientReceivedTime = Time.unscaledTime;
                        CoopHitEvents.Apply(hitEvent);
                        // This PC's own Penitent (client-side movement): the vanilla hurt animation, nothing else.
                        if (hitEvent.Kind == HitEventKind.Player && CoopClientMovement.IsClientOwned((int)hitEvent.Id))
                            CoopClientMovement.PlayLocalHurt(hitEvent.DirX);
                    }
                    break;

                case CoopPacketType.ClientOwnState:
                    if (IsOnlineHost) HandleClientOwnState(sender, data);
                    break;

                case CoopPacketType.ClientCorrection:
                    if (IsOnlineClient && ClientMovementCodec.TryDeserialize(data, out ClientCorrectionData correction))
                    {
                        lastClientReceivedTime = Time.unscaledTime;
                        CoopClientMovement.ClientReceiveCorrection(correction);
                    }
                    break;

                case CoopPacketType.ProgressionSync:
                    if (IsOnlineClient && ProgressionSyncCodec.TryDeserialize(data, out ProgressionSyncData prog))
                    {
                        lastClientReceivedTime = Time.unscaledTime;
                        Player2ProgressionSync.ReceiveClientProgression(prog);
                    }
                    break;

                case CoopPacketType.PlayerVfx:
                    if (IsOnlineClient && PlayerVfxCodec.TryDeserialize(data, out PlayerVfxEventData vfx))
                    {
                        lastClientReceivedTime = Time.unscaledTime;
                        CoopPlayerVfxEvents.Apply(vfx);
                    }
                    break;

                case CoopPacketType.Disconnect:
                    if (IsOnlineHost)
                    {
                        HandleClientDisconnect(sender);
                    }
                    else
                    {
                        HandleHostDisconnect();
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            if (Main.CoopLocal != null)
            {
                Blasphemous.ModdingAPI.ModLog.Error($"[CoopNetwork] Error procesando paquete tipo {packetType} de {sender}: {ex.Message}", Main.CoopLocal);
            }
        }
    }

    // =========================================================================
    // ENEMY SYNC (stubs del paso A; el paso B los rellena)
    // =========================================================================

    private void HandleEnemyState(CSteamID sender, byte[] data)
    {
        lastClientReceivedTime = Time.unscaledTime;
        EnemySyncClient.ApplyState(CoopNetworkProtocol.DeserializeEnemyState(data));
    }

    private void HandleEnemyEvent(CSteamID sender, byte[] data)
    {
        lastClientReceivedTime = Time.unscaledTime;
        EnemySyncClient.ApplyEvent(CoopNetworkProtocol.DeserializeEnemyEvent(data));
    }

    private void HandleEnemyFullSync(CSteamID sender, byte[] data)
    {
        lastClientReceivedTime = Time.unscaledTime;
        EnemySyncClient.ApplyFullSync(CoopNetworkProtocol.DeserializeEnemyFullSync(data));
    }

    private void HandleEnemySpawnClone(CSteamID sender, byte[] data)
    {
        lastClientReceivedTime = Time.unscaledTime;
        EnemySyncClient.ApplySpawnClones(EnemyCloneCodec.Deserialize(data));
    }

    private void HandleSceneReady(CSteamID sender, byte[] data)
    {
        EnemySyncHost.HandleSceneReady(sender, data);
        CoopOnlineSync.SendSlotInfoToAll();
        CoopOnlineSync.SendPrieDieusTo(sender);
        CoopSceneStateSync.SendFullTo(sender);
    }

    internal static int ConnectedClientCount => connectedClients.Count;

    internal static IEnumerable<CSteamID> ConnectedClientIds()
    {
        foreach (var c in connectedClients.Values) yield return c.SteamId;
    }

    internal static bool TryGetClientSlot(CSteamID id, out int slot)
    {
        if (connectedClients.TryGetValue(id.m_SteamID, out RemoteClientSession s)) { slot = s.SlotIndex; return true; }
        slot = -1;
        return false;
    }

    // =========================================================================
    // HANDSHAKE Y GESTIÓN DE SESIONES
    // =========================================================================

    public void SendHandshakeRequest()
    {
        if (!SteamManager.Initialized || CoopLobbyManager.HostSteamId == CSteamID.Nil) return;

        HandshakeRequestData req = new HandshakeRequestData
        {
            ProtocolVersion = CoopNetworkProtocol.CURRENT_PROTOCOL_VERSION,
            ClientSideMovement = CoopSettings.ClientSideMovement
        };

        // Un jugador por cada jugador local de este PC (configurados en el menú de unirse). Sin configuración: uno solo.
        IList<OnlineLocalPlayer> locals = OnlineLocalPlayers.All;
        if (locals.Count == 0)
        {
            req.Players.Add(new HandshakePlayer
            {
                Name = CoopGameConfig.Slots[1].Name,
                ColorIndex = CoopGameConfig.Slots[1].ColorIndex,
                SkinId = CoopGameConfig.Slots[1].SkinId,
                Device = (byte)OnlineLocalDevice.Auto
            });
        }
        else
        {
            for (int i = 0; i < locals.Count; i++)
            {
                req.Players.Add(new HandshakePlayer
                {
                    Name = locals[i].Name,
                    ColorIndex = locals[i].ColorIndex,
                    SkinId = locals[i].SkinId,
                    Device = (byte)locals[i].Device
                });
            }
        }

        byte[] packet = CoopNetworkProtocol.SerializeHandshakeRequest(req);
        SendPacket(CoopLobbyManager.HostSteamId, packet, CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);

        if (Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Info($"[CoopNetwork] Enviada solicitud de Handshake al anfitrión {CoopLobbyManager.HostSteamId} ({req.Players.Count} jugador(es) locales)", Main.CoopLocal);
        }
    }

    private void HandleHandshakeRequest(CSteamID sender, byte[] data)
    {
        HandshakeRequestData req = CoopNetworkProtocol.DeserializeHandshakeRequest(data);

        // 1. Verificar versión del protocolo
        if (req.ProtocolVersion != CoopNetworkProtocol.CURRENT_PROTOCOL_VERSION)
        {
            byte[] reject = CoopNetworkProtocol.SerializeHandshakeReject($"Versión de mod incompatible (Host: v{CoopNetworkProtocol.CURRENT_PROTOCOL_VERSION}, Cliente: v{req.ProtocolVersion})");
            SendPacket(sender, reject, CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
            return;
        }
        if (req.Players.Count == 0) req.Players.Add(new HandshakePlayer());

        // 2. Puestos para el cliente: si ya estaba conectado conserva los suyos; si no, se reparten (primero los que el
        //    anfitrión reservó como online, luego los sin asignar). Si no hay sitio para todos sus jugadores recibe los que haya.
        RemoteClientSession session;
        List<int> slots;
        bool reconnect = connectedClients.TryGetValue(sender.m_SteamID, out session);
        if (reconnect)
        {
            slots = new List<int>(session.Slots);
        }
        else
        {
            BuildFreeSlotMasks(out bool[] reservedFree, out bool[] otherFree);
            slots = CoopSlotAllocator.Allocate(req.Players.Count, reservedFree, otherFree);
        }

        // Capacity re-validation: the client checked the published free slots, but another PC may have taken them meanwhile.
        // Every player of the PC needs a slot (no partial joins).
        if (slots.Count == 0 || (!reconnect && slots.Count < req.Players.Count))
        {
            byte[] reject = CoopNetworkProtocol.SerializeHandshakeReject(CoopJoinCapacity.NotEnoughRoomMessage(reconnect ? 0 : slots.Count));
            SendPacket(sender, reject, CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
            return;
        }

        // 3. Asignar y configurar cada puesto con los datos de su jugador
        if (!reconnect) session = new RemoteClientSession { SteamId = sender, PcIndex = nextPcIndex++ };
        session.Slots = slots;
        session.LastPacketTime = Time.unscaledTime;

        // Client-side movement: honoured only when both ends enabled it, and only for the client's main player (first slot).
        bool honourClientMove = req.ClientSideMovement && CoopSettings.ClientSideMovement;
        session.ClientMoveSlot = honourClientMove && slots.Count > 0 ? slots[0] : -1;
        for (int k = 0; k < slots.Count; k++) CoopClientMovement.HostResetSlot(slots[k]);

        int maxSlot = 0;
        for (int k = 0; k < slots.Count; k++)
        {
            int slot = slots[k];
            HandshakePlayer pl = req.Players[Math.Min(k, req.Players.Count - 1)];
            PlayerSlotConfig cfg = CoopGameConfig.Slots[slot];

            // El color del texto lo decide el host si ya configuró este puesto como online; nombre y skin los decide el jugador online.
            // (On reconnect the session keeps the decision taken on the first connection.)
            if (!reconnect && cfg.Device == CoopDeviceType.RemoteSteam) session.HostColorSlots.Add(slot);
            ApplyGuestCosmetics(session, slot, pl.Name, pl.ColorIndex, pl.SkinId, CoopGameConfig.DefaultSkinId);
            CoopSaveManager.RememberOnlineGuest(slot, cfg.Name, cfg.ColorIndex, cfg.SkinId);
            session.SlotDevices[slot] = pl.Device;
            cfg.Device = CoopDeviceType.RemoteSteam;
            cfg.IsOnlineConnected = true;
            // Union fresca: el invitado copia la progresion del anfitrion al entrar a la partida (ver Player2ProgressionSync).
            if (!reconnect) Player2ProgressionSync.MarkPendingFreshJoin(slot);

            slotClients[slot] = session;
            slotInputs[slot] = new RemoteSlotInput { LastPacketTime = Time.unscaledTime };
            if (slot > maxSlot) maxSlot = slot;
        }
        connectedClients[sender.m_SteamID] = session;

        // Los puestos online deben contar dentro de la partida (al cambiar de escena se instancian según PlayerCount)
        CoopGameConfig.IsCoopEnabled = true;
        CoopGameConfig.PlayerCount = Mathf.Max(CoopGameConfig.PlayerCount, maxSlot + 1);

        // Push the guest's cosmetics to the registry (and to its label/skin if it is already spawned, e.g. on reconnect).
        for (int k = 0; k < slots.Count; k++) CoopLocal.RefreshGuestCosmetics(slots[k]);

        // 4. Instanciar dinámicamente a los Penitentes en el mundo del Anfitrión.
        //    Si el anfitrión aún está en los menús (configurando la partida) NO se instancia nada: los invitados quedan registrados
        //    y se crean con el resto de jugadores cuando empiece la partida (SpawnAllGuestPlayers), momento en que
        //    BroadcastSceneChange los lleva a la escena.
        bool hostInGame = IsHostInGameplay();
        if (hostInGame)
        {
            for (int k = 0; k < slots.Count; k++) CoopLocal.SpawnGuestPlayerDynamically(slots[k]);
        }

        // 5. Responder HandshakeAccept con los puestos asignados y la escena actual (vacía si el anfitrión sigue en menús)
        string currentScene = hostInGame ? (Core.LevelManager?.currentLevel?.LevelName ?? "") : "";
        byte[] assigned = new byte[slots.Count];
        for (int k = 0; k < slots.Count; k++) assigned[k] = (byte)slots[k];
        HandshakeAcceptData acc = new HandshakeAcceptData
        {
            AssignedSlots = assigned,
            CurrentScene = currentScene,
            HostPlayerName = CoopGameConfig.Slots[0].Name,
            HostColorIndex = CoopGameConfig.Slots[0].ColorIndex,
            HostSkinId = CoopGameConfig.Slots[0].SkinId,
            ClientSideMovement = honourClientMove
        };

        byte[] acceptPacket = CoopNetworkProtocol.SerializeHandshakeAccept(acc);
        SendPacket(sender, acceptPacket, CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        EnemySyncWorld.SendAllFlagsTo(sender);
        CoopOnlineSync.SendSlotInfoToAll();
        CoopOnlineSync.SendPrieDieusTo(sender);
        CoopSceneStateSync.SendFullTo(sender);
        if (hostInGame && slots.Count > 0) SendProgressionTo(sender, slots[0]);
        OnSessionPlayersChanged();

        if (Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Info($"[CoopNetwork] Cliente {sender} aceptado con {slots.Count} jugador(es) en puestos [{string.Join(",", slots.ConvertAll(x => (x + 1).ToString()).ToArray())}] en escena '{currentScene}' (pidió {req.Players.Count})", Main.CoopLocal);
        }
    }

    /// <summary>
    /// Host: validated write of an online guest's cosmetics into CoopGameConfig.Slots[slot]. The name is trimmed and capped,
    /// the color is ignored when the host preset it, and an unknown skin falls back to <paramref name="fallbackSkin"/>.
    /// </summary>
    private static void ApplyGuestCosmetics(RemoteClientSession session, int slot, string name, int colorIndex, string skinId, string fallbackSkin)
    {
        PlayerSlotConfig cfg = CoopGameConfig.Slots[slot];
        cfg.Name = CoopGameConfig.SanitizePlayerName(name, $"Jugador {slot + 1}");
        if (!session.HostColorSlots.Contains(slot)) cfg.ColorIndex = Mathf.Clamp(colorIndex, 0, CoopGameConfig.Palette.Length - 1);
        if (CoopGameConfig.IsKnownSkin(skinId)) cfg.SkinId = CoopGameConfig.AvailableSkins[CoopGameConfig.GetSkinIndex(skinId)].Id;
        else cfg.SkinId = CoopGameConfig.IsKnownSkin(fallbackSkin) ? fallbackSkin : CoopGameConfig.DefaultSkinId;
    }

    /// <summary>Host: an online guest changed its name / color / skin after joining.</summary>
    private void HandlePlayerCosmetics(CSteamID sender, byte[] data)
    {
        if (!connectedClients.TryGetValue(sender.m_SteamID, out RemoteClientSession session)) return;
        PlayerCosmeticsData c = CoopCosmeticsCodec.Deserialize(data);
        int slot = c.Slot;
        // A client may only change the slots it controls
        if (slot < 1 || slot > 3 || !session.Slots.Contains(slot)) return;
        session.LastPacketTime = Time.unscaledTime;

        // An invalid skin keeps the current one
        ApplyGuestCosmetics(session, slot, c.Name, c.ColorIndex, c.SkinId, CoopGameConfig.Slots[slot].SkinId);
        CoopSaveManager.RememberOnlineGuest(slot, CoopGameConfig.Slots[slot].Name, CoopGameConfig.Slots[slot].ColorIndex, CoopGameConfig.Slots[slot].SkinId);
        session.SlotDevices[slot] = c.Device;
        CoopLocal.RefreshGuestCosmetics(slot);
        CoopOnlineSync.SendSlotInfoToAll();
        OnSessionPlayersChanged();

        if (Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Info($"[CoopNetwork] P{slot + 1} updated cosmetics: name='{CoopGameConfig.Slots[slot].Name}' color={CoopGameConfig.Slots[slot].ColorIndex} skin={CoopGameConfig.Slots[slot].SkinId}", Main.CoopLocal);
        }
    }

    /// <summary>
    /// Client: changes the main local player's online cosmetics in game (pause menu). Every local player chose its own
    /// values on the customization screen, so the other ones are left untouched; the puppets are refreshed and the host is told.
    /// </summary>
    internal static void SetLocalCosmetics(string name, int colorIndex, string skinId)
    {
        if (OnlineLocalPlayers.Count == 0) return;
        int paletteSize = CoopGameConfig.Palette.Length;
        OnlineLocalPlayer main = OnlineLocalPlayers.All[0];
        main.Name = CoopGameConfig.SanitizePlayerName(name, main.Name);
        main.ColorIndex = (colorIndex % paletteSize + paletteSize) % paletteSize;
        main.SkinId = CoopGameConfig.IsKnownSkin(skinId) ? skinId : CoopGameConfig.DefaultSkinId;
        CoopOnlineSync.ApplyLocalPlayersToSlots();
        SendLocalCosmetics();
    }

    /// <summary>
    /// Client: sends the current name / color / skin / device of every local online player that already has a host slot.
    /// No-op before the handshake is accepted (the handshake itself carries the initial values).
    /// </summary>
    internal static void SendLocalCosmetics()
    {
        if (!IsOnlineClient || CoopLobbyManager.HostSteamId == CSteamID.Nil) return;
        IList<OnlineLocalPlayer> locals = OnlineLocalPlayers.All;
        for (int i = 0; i < locals.Count; i++)
        {
            OnlineLocalPlayer p = locals[i];
            if (p.Slot < 1 || p.Slot > 3) continue;
            byte[] packet = CoopCosmeticsCodec.Serialize(new PlayerCosmeticsData
            {
                Slot = (byte)p.Slot,
                Name = p.Name,
                ColorIndex = p.ColorIndex,
                SkinId = p.SkinId,
                Device = (byte)p.Device
            });
            SendPacket(CoopLobbyManager.HostSteamId, packet, CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        }
    }

    /// <summary>true si el anfitrión ya está dentro de una partida (hay Penitente P1 y no está en el menú principal).</summary>
    internal static bool IsHostInGameplay()
    {
        try
        {
            if (Core.Logic == null || Core.Logic.Penitent == null) return false;
            if (Core.GameModeManager != null && Core.GameModeManager.IsCurrentMode(GameModeManager.GAME_MODES.MENU)) return false;
            return Core.LevelManager != null && Core.LevelManager.currentLevel != null;
        }
        catch { return false; }
    }

    private void HandleHandshakeAccept(CSteamID sender, byte[] data)
    {
        HandshakeAcceptData acc = CoopNetworkProtocol.DeserializeHandshakeAccept(data);
        int requested = Math.Max(1, OnlineLocalPlayers.Count);

        int[] slots = new int[acc.AssignedSlots.Length];
        for (int i = 0; i < slots.Length; i++) slots[i] = acc.AssignedSlots[i];
        LocalAssignedSlots = slots.Length > 0 ? slots : new int[] { 1 };
        lastClientReceivedTime = Time.unscaledTime;
        HandshakeAccepted = true;
        CoopClientMovement.OnClientHandshakeAccepted(acc.ClientSideMovement && CoopSettings.ClientSideMovement);

        // Si el anfitrión no tenía sitio para todos los jugadores locales, se conservan solo los aceptados
        if (OnlineLocalPlayers.Count > 0)
        {
            OnlineLocalPlayers.TrimTo(LocalAssignedSlots.Length);
            for (int i = 0; i < OnlineLocalPlayers.Count && i < LocalAssignedSlots.Length; i++)
                OnlineLocalPlayers.All[i].Slot = LocalAssignedSlots[i];
        }
        CoopOnlineSync.ApplyLocalPlayersToSlots();

        if (Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Info($"[CoopNetwork] ¡Handshake Aceptado! Puestos asignados: {LocalAssignedSlots.Length} de {requested} (primero: P{LocalAssignedSlot + 1}). Escena anfitrión: '{acc.CurrentScene}'", Main.CoopLocal);

            // [HandshakeDiag] configuración local de co-op y dispositivos asignados a cada puesto (solo logs)
            string localsDesc = "";
            for (int i = 0; i < OnlineLocalPlayers.Count; i++)
            {
                OnlineLocalPlayer lp = OnlineLocalPlayers.All[i];
                localsDesc += $" [{i}: slot=P{lp.Slot + 1} name='{lp.Name}' device={lp.Device}]";
            }
            Blasphemous.ModdingAPI.ModLog.Info($"[HandshakeDiag] PlayerCount={CoopGameConfig.PlayerCount} IsCoopEnabled={CoopGameConfig.IsCoopEnabled} locals:{localsDesc}", Main.CoopLocal);
        }

        // Cargar la escena del anfitrión si el cliente no está en ella
        string myScene = Core.LevelManager?.currentLevel?.LevelName ?? "";
        if (!string.IsNullOrEmpty(acc.CurrentScene) && myScene != acc.CurrentScene)
        {
            CoopMainMenuCloser.CloseIfOpen();
            Core.SpawnManager?.PrepareForCommandSpawn(acc.CurrentScene);
            Core.LevelManager?.ChangeLevel(acc.CurrentScene, false, true, true);
        }

        // Si el anfitrión aún no empezó la partida, el invitado espera con el modal abierto (se cierra al llegar el cambio de escena)
        if (string.IsNullOrEmpty(acc.CurrentScene))
        {
            CoopJoinLobbyUI.ShowWaitingForHost();
            return;
        }

        // Cerrar la interfaz modal de unión
        CoopJoinLobbyUI.Hide();
    }

    private void HandleHandshakeReject(CSteamID sender, byte[] data)
    {
        string reason = CoopNetworkProtocol.DeserializeHandshakeReject(data);
        if (Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Error($"[CoopNetwork] Conexión rechazada por el anfitrión: {reason}", Main.CoopLocal);
        }
        CoopLobbyManager.Instance.LeaveLobby();
        CoopJoinLobbyUI.NotifyRejected(reason);
    }

    private void HandleClientDisconnect(CSteamID sender)
    {
        if (connectedClients.TryGetValue(sender.m_SteamID, out RemoteClientSession session))
        {
            connectedClients.Remove(sender.m_SteamID);
            List<int> slots = new List<int>(session.Slots);
            for (int i = 0; i < slots.Count; i++)
            {
                int slot = slots[i];
                if (slot < 0 || slot >= 4) continue;
                slotClients[slot] = null;
                slotInputs[slot] = null;
                CoopClientMovement.HostResetSlot(slot);
                CoopLocal.DespawnGuestPlayerDynamically(slot);
                CoopGameConfig.Slots[slot].IsOnlineConnected = false;
            }
            SteamNetworking.CloseP2PSessionWithUser(sender);
            OnSessionPlayersChanged();

            if (Main.CoopLocal != null)
            {
                Blasphemous.ModdingAPI.ModLog.Info($"[CoopNetwork] Cliente {sender} desconectado limpiamente ({slots.Count} puesto(s) liberados).", Main.CoopLocal);
            }
        }
    }

    private void HandleHostDisconnect()
    {
        if (Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Info("[CoopNetwork] El Anfitrión ha cerrado la partida.", Main.CoopLocal);
        }
        CoopLobbyManager.Instance.LeaveLobby();
    }

    private void CheckClientTimeouts()
    {
        List<ulong> toRemove = null;
        foreach (var kvp in connectedClients)
        {
            if (Time.unscaledTime - kvp.Value.LastPacketTime > 6.0f) // 6 segundos sin paquetes
            {
                if (toRemove == null) toRemove = new List<ulong>();
                toRemove.Add(kvp.Key);
            }
        }

        if (toRemove != null)
        {
            foreach (ulong id in toRemove)
            {
                HandleClientDisconnect(new CSteamID(id));
            }
        }
    }

    // =========================================================================
    // STREAMING DE INPUTS (FASE 4 - CLIENTE -> HOST)
    // =========================================================================

    private void StreamLocalClientInput()
    {
        if (CoopLobbyManager.HostSteamId == CSteamID.Nil) return;

        IList<OnlineLocalPlayer> locals = OnlineLocalPlayers.All;
        if (locals.Count == 0)
        {
            // Sin configuración de jugadores locales: un solo jugador con teclado + mando (comportamiento clásico)
            SendLocalInput(LocalAssignedSlot, OnlineLocalDevice.Auto);
            return;
        }

        for (int k = 0; k < locals.Count; k++)
        {
            int slot = locals[k].Slot >= 0 ? locals[k].Slot : (k < LocalAssignedSlots.Length ? LocalAssignedSlots[k] : -1);
            if (slot < 0) continue;
            SendLocalInput(slot, locals[k].Device);
        }
    }

    private float nextDashDiagLog; // [DashDiag] throttle (solo logs)
    private readonly InputSendGate[] localInputGates =
    {
        new InputSendGate(),
        new InputSendGate(),
        new InputSendGate(),
        new InputSendGate()
    };

    private static bool KeyHeld(KeyCode key) => key != KeyCode.None && Input.GetKey(key);

    /// <summary>Lee el dispositivo de UN jugador local y envía su input al anfitrión para su puesto.</summary>
    private void SendLocalInput(int slot, OnlineLocalDevice device)
    {
        CoopButtonFlags buttons = CoopButtonFlags.None;
        float ax = 0f;
        float ay = 0f;

        bool useKeyboard = device == OnlineLocalDevice.Auto || device == OnlineLocalDevice.Keyboard;
        Rewired.Joystick pad = null;
        if (device == OnlineLocalDevice.Auto)
        {
            pad = Player2Pad.GetPadForSlot(0) ?? Player2Pad.Pad;
        }
        else
        {
            int padIdx = OnlineLocalPlayers.PadIndexOf(device);
            if (padIdx >= 0) pad = Player2Pad.GetJoystickByIndex(padIdx);
        }

        if (useKeyboard)
        {
            PlayerControlBindings kb = CoopControlsConfig.GetBindings(0);
            if (KeyHeld(kb.KeyLeft) || Input.GetKey(KeyCode.LeftArrow)) { buttons |= CoopButtonFlags.Left; ax -= 1f; }
            if (KeyHeld(kb.KeyRight) || Input.GetKey(KeyCode.RightArrow)) { buttons |= CoopButtonFlags.Right; ax += 1f; }
            if (KeyHeld(kb.KeyUp) || Input.GetKey(KeyCode.UpArrow)) { buttons |= CoopButtonFlags.Up; ay += 1f; }
            if (KeyHeld(kb.KeyDown) || Input.GetKey(KeyCode.DownArrow)) { buttons |= CoopButtonFlags.Down; ay -= 1f; }

            if (KeyHeld(kb.KeyJump)) buttons |= CoopButtonFlags.Jump;
            if (KeyHeld(kb.KeyAttack)) buttons |= CoopButtonFlags.Attack;
            if (KeyHeld(kb.KeyDash)) buttons |= CoopButtonFlags.Dash;
            if (KeyHeld(kb.KeyParry)) buttons |= CoopButtonFlags.Parry;
            if (KeyHeld(kb.KeyHeal)) buttons |= CoopButtonFlags.Heal;
            if (KeyHeld(kb.KeyInteract)) buttons |= CoopButtonFlags.Interact;
            if (KeyHeld(kb.KeyPrayer)) buttons |= CoopButtonFlags.Prayer;
            if (KeyHeld(kb.KeyPause)) buttons |= CoopButtonFlags.Pause;
            if (KeyHeld(kb.KeyMenu) || Input.GetKey(KeyCode.Tab)) buttons |= CoopButtonFlags.Menu;
            if (KeyHeld(kb.KeyRange)) buttons |= CoopButtonFlags.Range;
        }

        if (pad != null)
        {
            float padX = pad.GetAxis(Player2Pad.AxisLeftStickX);
            float padY = pad.GetAxis(Player2Pad.AxisLeftStickY);
            if (Mathf.Abs(padX) > 0.3f) { ax = padX; if (padX > 0) buttons |= CoopButtonFlags.Right; else buttons |= CoopButtonFlags.Left; }
            if (Mathf.Abs(padY) > 0.3f) { ay = padY; if (padY > 0) buttons |= CoopButtonFlags.Up; else buttons |= CoopButtonFlags.Down; }

            if (Player2Pad.GetJumpHeld(pad, 0)) buttons |= CoopButtonFlags.Jump;
            if (Player2Pad.GetAttackHeld(pad, 0)) buttons |= CoopButtonFlags.Attack;
            if (Player2Pad.GetDashHeld(pad, 0)) buttons |= CoopButtonFlags.Dash;
            if (Player2Pad.GetParryHeld(pad, 0)) buttons |= CoopButtonFlags.Parry;
            if (Player2Pad.GetHealHeld(pad, 0)) buttons |= CoopButtonFlags.Heal;
            if (Player2Pad.GetInteractHeld(pad, 0)) buttons |= CoopButtonFlags.Interact;
            if (Player2Pad.GetPrayerActivateHeld(pad, 0)) buttons |= CoopButtonFlags.Prayer;
            if (Player2Pad.GetStartHeld(pad)) buttons |= CoopButtonFlags.Pause;
            if (Player2Pad.GetMenuHeld(pad, 0)) buttons |= CoopButtonFlags.Menu;
            if (Player2Pad.GetRangeHeld(pad, 0)) buttons |= CoopButtonFlags.Range;
        }

        // Con un menú propio abierto (el juego ya no se pausa en online) su personaje no debe moverse en el anfitrión
        if (Player2MenuView.IsShowingAnyMenu || CoopPlayerPauseMenu.IsOpen) { buttons = CoopButtonFlags.None; ax = 0f; ay = 0f; }

        if (slot >= 0 && slot < localInputGates.Length && !localInputGates[slot].ShouldSend(Time.unscaledTime, (ushort)buttons))
        {
            return;
        }

        // [DashDiag] throttled 0.5s: input de dash/abajo que sale hacia el anfitrión (solo logs)
        if ((buttons & (CoopButtonFlags.Dash | CoopButtonFlags.Down)) != 0 && Time.unscaledTime >= nextDashDiagLog)
        {
            nextDashDiagLog = Time.unscaledTime + 0.5f;
            string padName = pad != null ? pad.name : "null";
            var axes = new System.Text.StringBuilder();
            if (pad != null)
            {
                for (int a = 0; a <= 5; a++) axes.Append(a > 0 ? " " : "").Append(a).Append('=').Append(pad.GetAxis(a).ToString("F3"));
            }
            DashParryDebugLog.LogVerbose(
                $"[DashDiag] slot=P{slot + 1} device={device} pad={padName} axes[{axes}] " +
                $"GetDashHeld={pad != null && Player2Pad.GetDashHeld(pad)} GetDown={pad != null && Player2Pad.GetDown(pad)} " +
                $"buttons=0x{((int)buttons).ToString("X")}");
        }

        // Empaquetar y enviar a 60Hz sin retraso (UnreliableNoDelay); un paquete por puesto
        PlayerInputData inputData = new PlayerInputData
        {
            SlotIndex = (byte)slot,
            Sequence = ++localInputSequence,
            Buttons = buttons,
            AxisX = (short)Mathf.Clamp((int)(ax * 1000f), -1000, 1000),
            AxisY = (short)Mathf.Clamp((int)(ay * 1000f), -1000, 1000)
        };

        byte[] packet = CoopNetworkProtocol.SerializePlayerInput(inputData);
        SendPacket(CoopLobbyManager.HostSteamId, packet, CHANNEL_INPUT, EP2PSend.k_EP2PSendUnreliableNoDelay);
    }

    /// <summary>F9 en un cliente online: intercambia teclado/mando solo entre SUS jugadores locales.</summary>
    private void CycleLocalOnlineDevices()
    {
        int holder;
        if (!OnlineLocalPlayers.CycleKeyboard(out holder)) return;
        OnlineLocalPlayer p = OnlineLocalPlayers.All[holder];
        Player2ModeIndicator.ShowPlayer(p.Slot >= 0 ? p.Slot : holder, p.Name);
        Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
        SendLocalCosmetics(); // carries the new devices (host players list)
    }

    private void HandlePlayerInput(CSteamID sender, byte[] data)
    {
        if (!connectedClients.TryGetValue(sender.m_SteamID, out RemoteClientSession session)) return;

        PlayerInputData input = CoopNetworkProtocol.DeserializePlayerInput(data);

        // El puesto del paquete debe pertenecer a este cliente (un cliente no puede manejar puestos ajenos)
        int slot = input.SlotIndex;
        if (slot < 1 || slot > 3 || !session.Slots.Contains(slot)) return;
        RemoteSlotInput si = slotInputs[slot];
        if (si == null) { si = new RemoteSlotInput(); slotInputs[slot] = si; }

        // Aceptar solo secuencias recientes para evitar desorden de paquetes UDP
        if (input.Sequence >= si.LastSequence || (si.LastSequence - input.Sequence > 30000))
        {
            si.LastSequence = input.Sequence;
            si.PendingDown |= input.Buttons & ~si.CurrentButtons;
            si.CurrentButtons = input.Buttons;
            si.AxisX = input.AxisX / 1000f;
            si.AxisY = input.AxisY / 1000f;
            si.LastPacketTime = Time.unscaledTime;
            session.LastPacketTime = Time.unscaledTime;
        }
    }

    /// <summary>Host -> client (reliable): sends the authoritative progression snapshot for <paramref name="slot"/>.</summary>
    internal static void SendProgressionTo(CSteamID clientId, int slot)
    {
        if (!IsOnlineHost || clientId == CSteamID.Nil || slot <= 0 || slot >= 4) return;
        Gameplay.GameControllers.Penitent.Penitent p1 = Core.Logic != null ? Core.Logic.Penitent : null;
        if (p1 == null) return;
        ProgressionSyncData data = Player2ProgressionSync.BuildForSlot(slot, p1);
        SendPacket(clientId, ProgressionSyncCodec.Serialize(data), CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
    }

    /// <summary>Host: pushes <paramref name="slot"/>'s current progression to the connected Steam client owning that slot.</summary>
    internal static void SendProgressionForSlot(int slot)
    {
        if (!IsOnlineHost || slot <= 0 || slot >= slotClients.Length) return;
        RemoteClientSession session = slotClients[slot];
        if (session == null || session.Slots.Count == 0 || session.Slots[0] != slot) return;
        SendProgressionTo(session.SteamId, slot);
    }

    /// <summary>Host: pushes updated progression to every connected remote client's main slot.</summary>
    internal static void SendProgressionToConnectedClients()
    {
        if (!IsOnlineHost || connectedClients.Count == 0) return;
        foreach (RemoteClientSession session in connectedClients.Values)
        {
            if (session != null && session.Slots.Count > 0) SendProgressionTo(session.SteamId, session.Slots[0]);
        }
    }

    /// <summary>Host: position report of a client that owns its main player's movement (see CoopClientMovement).</summary>
    private void HandleClientOwnState(CSteamID sender, byte[] data)
    {
        if (!connectedClients.TryGetValue(sender.m_SteamID, out RemoteClientSession session)) return;
        if (!ClientMovementCodec.TryDeserialize(data, out ClientOwnStateData state)) return;
        int slot = state.Slot;
        if (slot < 1 || slot > 3 || session.ClientMoveSlot != slot || !session.Slots.Contains(slot)) return;
        session.LastPacketTime = Time.unscaledTime;
        CoopNetDiag.OnOwnState(slot);
        CoopClientMovement.HostReceive(slot, state);
    }

    /// <summary>Host: the slot belongs to a client that owns its position (flag honoured at handshake).</summary>
    internal static bool IsClientMoveSlot(int slot)
    {
        if (slot < 1 || slot > 3) return false;
        RemoteClientSession s = slotClients[slot];
        return s != null && s.ClientMoveSlot == slot;
    }

    /// <summary>Host -> client (reliable): place the client's local Penitent of <paramref name="slot"/>.</summary>
    internal static void SendClientCorrection(int slot, ClientCorrectionData correction)
    {
        if (slot < 1 || slot > 3 || slotClients[slot] == null) return;
        CoopNetDiag.OnCorrection(correction.Reason);
        SendPacket(slotClients[slot].SteamId, ClientMovementCodec.Serialize(correction), CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
    }

    private const float StaleInputSeconds = 0.5f;

    private void UpdateHostInputTransitions()
    {
        for (int i = 1; i < 4; i++)
        {
            RemoteSlotInput si = slotInputs[i];
            if (slotClients[i] == null || si == null) continue;

            // El cliente transmite siempre (60 Hz): si no llega nada en 0.5 s el ultimo estado esta obsoleto y un boton
            // "mantenido" (p. ej. Arriba) se quedaria pulsado para siempre. Se libera todo.
            if (Time.unscaledTime - si.LastPacketTime > StaleInputSeconds)
            {
                si.CurrentButtons = CoopButtonFlags.None;
                si.AxisX = 0f;
                si.AxisY = 0f;
                si.PendingDown = CoopButtonFlags.None;
            }
            si.ButtonsDown = (si.CurrentButtons & ~si.PrevButtons) | si.PendingDown;
            si.PendingDown = CoopButtonFlags.None;
            si.ButtonsUp = ~si.CurrentButtons & si.PrevButtons;
            si.PrevButtons = si.CurrentButtons;
        }
    }

    // =========================================================================
    // CONSULTA DE INPUT REMOTO (Para Player2Input en el Host)
    // =========================================================================

    private static RemoteSlotInput RemoteInput(int slot)
    {
        if (slot < 0 || slot >= 4) return null;
        return slotClients[slot] != null ? slotInputs[slot] : null;
    }

    private const CoopButtonFlags MovementDirections = CoopButtonFlags.Left | CoopButtonFlags.Right | CoopButtonFlags.Up | CoopButtonFlags.Down;
    private static readonly bool[] guestMovementSuppressed = new bool[4];

    /// <summary>Host: while a traversal animation (wall cling, ladder, fall...) is reported by the client, its guest ignores the directional input.</summary>
    internal static void SetGuestMovementSuppressed(int slot, bool suppressed)
    {
        if (slot >= 0 && slot < 4) guestMovementSuppressed[slot] = suppressed;
    }

    private static bool MovementSuppressed(int slot) { return slot >= 0 && slot < 4 && guestMovementSuppressed[slot]; }

    public static bool GetRemoteButton(int slot, CoopButtonFlags button)
    {
        if (MovementSuppressed(slot)) button &= ~MovementDirections;
        RemoteSlotInput si = RemoteInput(slot);
        return si != null && (si.CurrentButtons & button) != 0;
    }

    public static bool GetRemoteButtonDown(int slot, CoopButtonFlags button)
    {
        if (MovementSuppressed(slot)) button &= ~MovementDirections;
        RemoteSlotInput si = RemoteInput(slot);
        return si != null && (si.ButtonsDown & button) != 0;
    }

    public static bool GetRemoteButtonUp(int slot, CoopButtonFlags button)
    {
        if (MovementSuppressed(slot)) button &= ~MovementDirections;
        RemoteSlotInput si = RemoteInput(slot);
        return si != null && (si.ButtonsUp & button) != 0;
    }

    public static float GetRemoteAxisX(int slot)
    {
        if (MovementSuppressed(slot)) return 0f;
        RemoteSlotInput si = RemoteInput(slot);
        return si != null ? si.AxisX : 0f;
    }

    public static float GetRemoteAxisY(int slot)
    {
        if (MovementSuppressed(slot)) return 0f;
        RemoteSlotInput si = RemoteInput(slot);
        return si != null ? si.AxisY : 0f;
    }

    public static bool HasRemoteInput(int slot)
    {
        RemoteSlotInput si = RemoteInput(slot);
        return si != null && (si.CurrentButtons != CoopButtonFlags.None || Mathf.Abs(si.AxisX) > 0.2f || Mathf.Abs(si.AxisY) > 0.2f);
    }

    // =========================================================================
    // REPLICACIÓN DE ESTADO DEL MUNDO (HOST -> CLIENTES)
    // =========================================================================

    public void BroadcastSceneChange(string sceneName)
    {
        if (!IsOnlineHost || connectedClients.Count == 0) return;

        CoopOnlineSync.SendSlotInfoToAll();
        byte[] packet = CoopNetworkProtocol.SerializeSceneChange(sceneName);
        foreach (var client in connectedClients.Values)
        {
            SendPacket(client.SteamId, packet, CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        }

        if (Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Info($"[CoopNetwork] Notificado cambio de escena a clientes: '{sceneName}'", Main.CoopLocal);
        }
    }

    /// <summary>Host: send the scene-change notification to a single peer (same payload as BroadcastSceneChange).</summary>
    internal void SendSceneChangeTo(CSteamID target, string sceneName)
    {
        if (!IsOnlineHost) return;
        byte[] packet = CoopNetworkProtocol.SerializeSceneChange(sceneName);
        SendPacket(target, packet, CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        if (Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Info($"[CoopNetwork] Reenviado cambio de escena a {target}: '{sceneName}'", Main.CoopLocal);
        }
    }

    private void HandleSceneChange(CSteamID sender, byte[] data)
    {
        lastClientReceivedTime = Time.unscaledTime;
        string sceneName = CoopNetworkProtocol.DeserializeSceneChange(data);
        string current = Core.LevelManager?.currentLevel?.LevelName ?? "";
        if (!string.IsNullOrEmpty(sceneName) && current != sceneName)
        {
            if (Main.CoopLocal != null)
            {
                Blasphemous.ModdingAPI.ModLog.Info($"[CoopNetwork] Recibido cambio de escena del Host: '{sceneName}', cargando...", Main.CoopLocal);
            }
            CoopJoinLobbyUI.Hide();
            CoopMainMenuCloser.CloseIfOpen();
            Core.SpawnManager?.PrepareForCommandSpawn(sceneName);
            Core.LevelManager?.ChangeLevel(sceneName, false, true, true);
        }
        else if (!string.IsNullOrEmpty(sceneName))
        {
            if (Main.CoopLocal != null)
            {
                Blasphemous.ModdingAPI.ModLog.Info($"[CoopNetwork] Ya en escena '{sceneName}', reenviando SceneReady", Main.CoopLocal);
            }
            EnemySyncClient.SendSceneReady();
        }
    }

    // Host-side velocity of each player slot, from the position delta between two broadcasts (unscaled time).
    private const float WorldVelocityMaxGap = 0.2f;
    private readonly Vector2[] worldLastPos = new Vector2[CoopPlayerRegistry.MaxPlayers];
    private readonly float[] worldLastTime = new float[CoopPlayerRegistry.MaxPlayers];
    private readonly bool[] worldHasLast = new bool[CoopPlayerRegistry.MaxPlayers];

    private Vector2 MeasureWorldVelocity(int slot, Vector2 pos, float now)
    {
        Vector2 velocity = Vector2.zero;
        if (worldHasLast[slot])
        {
            float dt = now - worldLastTime[slot];
            Vector2 delta = pos - worldLastPos[slot];
            // A gap in the stream or a jump (teleport, scene change) is not movement: send zero velocity.
            if (dt > 0f && dt <= WorldVelocityMaxGap && delta.magnitude <= SnapshotInterpolator.TeleportDistance)
            {
                velocity = delta / dt;
            }
        }
        worldHasLast[slot] = true;
        worldLastPos[slot] = pos;
        worldLastTime[slot] = now;
        return velocity;
    }

    private readonly List<PlayerStateSync> activeWorldPlayers = new List<PlayerStateSync>(CoopPlayerRegistry.MaxPlayers);
    private readonly PlayerStateSync[][] reusableWorldArrays =
    {
        new PlayerStateSync[0],
        new PlayerStateSync[1],
        new PlayerStateSync[2],
        new PlayerStateSync[3],
        new PlayerStateSync[4]
    };
    private readonly WorldStateData reusableWorldState = new WorldStateData();

    private void BroadcastWorldState()
    {
        float now = Time.unscaledTime;
        activeWorldPlayers.Clear();
        for (int i = 0; i < CoopPlayerRegistry.MaxPlayers; i++)
        {
            var slot = CoopPlayerRegistry.GetSlot(i);
            var pen = slot?.Instance;
            if (pen == null && i == 0) pen = Core.Logic?.Penitent;
            if (pen == null)
            {
                worldHasLast[i] = false;
                continue;
            }

            Vector2 pos = pen.transform.position;
            Vector2 velocity = MeasureWorldVelocity(i, pos, now);
            PlayerStateSync sync = new PlayerStateSync
            {
                SlotIndex = (byte)i,
                PosX = pos.x,
                PosY = pos.y,
                VelX = velocity.x,
                VelY = velocity.y,
                FacingRight = (pen.SpriteRenderer != null) ? !pen.SpriteRenderer.flipX : true,
                AnimStateHash = CoopAnimationStates.GetStateHash(pen.Animator),
                AnimNormTime = CoopAnimationStates.GetNormTime(pen.Animator),
                AnimBools = CoopAnimationStates.ReadBools(pen.Animator),
                CurrentHp = (pen.Stats?.Life != null) ? pen.Stats.Life.Current : 100f,
                MaxHp = (pen.Stats?.Life != null) ? pen.Stats.Life.CurrentMax : 100f,
                CurrentFervour = (pen.Stats?.Fervour != null) ? pen.Stats.Fervour.Current : 0f,
                MaxFervour = (pen.Stats?.Fervour != null) ? pen.Stats.Fervour.CurrentMax : 100f,
                Purge = (pen.Stats?.Purge != null) ? (int)pen.Stats.Purge.Current : 0,
                Flasks = (byte)((pen.Stats?.Flask != null) ? pen.Stats.Flask.Current : 0),
                IsDead = (pen.Status != null) ? pen.Status.Dead : false
            };
            // Client-owned slot: the animation the client actually shows (wall cling, dash, fall, ladder...) is what everybody sees.
            if (i > 0 && IsClientMoveSlot(i) && CoopClientMovement.TryGetReportedAnim(i, out int repHash, out byte repNorm, out ulong repBools, out bool repFacing))
            {
                sync.AnimStateHash = repHash;
                sync.AnimNormTime = repNorm;
                sync.AnimBools = repBools;
                sync.FacingRight = repFacing;
            }
            activeWorldPlayers.Add(sync);
        }

        if (activeWorldPlayers.Count == 0) return;

        PlayerStateSync[] players = reusableWorldArrays[activeWorldPlayers.Count];
        activeWorldPlayers.CopyTo(players);
        reusableWorldState.Sequence = ++hostWorldSequence;
        reusableWorldState.SceneHash = EnemySyncRegistry.SceneHash16();
        reusableWorldState.Players = players;

        byte[] packet = CoopNetworkProtocol.SerializeWorldState(reusableWorldState);
        foreach (var client in connectedClients.Values)
        {
            SendPacket(client.SteamId, packet, CHANNEL_STATE, EP2PSend.k_EP2PSendUnreliableNoDelay);
        }
    }

    private void HandleWorldState(CSteamID sender, byte[] data)
    {
        lastClientReceivedTime = Time.unscaledTime;
        WorldStateData state = CoopNetworkProtocol.DeserializeWorldState(data);
        CoopNetDiag.OnWorldState(state.Sequence);
        CoopClientWorldSync.Instance.ApplyWorldState(state);
    }

    private void SendPingToHost()
    {
        if (CoopLobbyManager.HostSteamId != CSteamID.Nil)
        {
            CoopNetDiag.OnPingSent();
            SendPacket(CoopLobbyManager.HostSteamId, CoopNetworkProtocol.SerializeSimple(CoopPacketType.Ping), CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        }
    }

    // =========================================================================
    // SESSION: FREE SLOTS, PING AND PLAYERS LIST (HOST)
    // =========================================================================

    /// <summary>Slots 1..3 a new client could take: reserved online by the host, or unassigned (see HandleHandshakeRequest).</summary>
    private static void BuildFreeSlotMasks(out bool[] reservedFree, out bool[] otherFree)
    {
        reservedFree = new bool[4];
        otherFree = new bool[4];
        for (int i = 1; i < 4; i++)
        {
            bool free = slotClients[i] == null && !CoopGameConfig.Slots[i].IsOnlineConnected;
            reservedFree[i] = free && CoopGameConfig.Slots[i].Device == CoopDeviceType.RemoteSteam;
            otherFree[i] = free && CoopGameConfig.Slots[i].Device == CoopDeviceType.Unassigned;
        }
    }

    /// <summary>Host: how many players a new client PC can bring right now (published in the Steam lobby data).</summary>
    internal static int ComputeFreeOnlineSlots()
    {
        BuildFreeSlotMasks(out bool[] reservedFree, out bool[] otherFree);
        return CoopSlotAllocator.CountFree(reservedFree, otherFree);
    }

    private void HostSessionTick()
    {
        CoopLobbyManager.PublishFreeSlots(ComputeFreeOnlineSlots());
        if (connectedClients.Count == 0) return;

        uint probeSequence = ++rttSequence;
        uint probeSentMs = NowMs();
        byte[] ping = CoopRttCodec.Serialize(CoopSessionPackets.PacketRttPing, probeSequence, probeSentMs);
        foreach (var client in connectedClients.Values)
        {
            CoopRttCodec.TrackProbe(client.PendingRttProbes, probeSequence, probeSentMs);
            SendPacket(client.SteamId, ping, CHANNEL_RELIABLE, EP2PSend.k_EP2PSendUnreliableNoDelay);
        }

        BroadcastRoster();
    }

    /// <summary>Diagnostics (CoopNetDiag): worst smoothed RTT (ms) across the connected client PCs, -1 when none measured.</summary>
    internal static int DiagHostRttMs()
    {
        int worst = -1;
        foreach (RemoteClientSession s in connectedClients.Values)
            if (s.PingMs > worst) worst = s.PingMs;
        return worst;
    }

    private void HandleRttPong(CSteamID sender, byte[] data)
    {
        if (!connectedClients.TryGetValue(sender.m_SteamID, out RemoteClientSession session)) return;
        if (!CoopRttCodec.TryDeserialize(data, out uint seq, out uint sentMs)) return;
        session.LastPacketTime = Time.unscaledTime;
        // Only a pong answering a pending probe (same sequence and send time) is measured; unknown or duplicated pongs are ignored.
        if (!CoopRttCodec.TryMatchProbe(session.PendingRttProbes, seq, sentMs)) return;
        int rtt = CoopRttCodec.RoundTripMs(sentMs, NowMs());
        if (rtt < 0 || rtt > CoopRttCodec.MaxSampleMs) return;
        CoopRttCodec.AddSample(session.RttSamples, rtt);
        session.PingMs = CoopRttCodec.Median(session.RttSamples);
    }

    /// <summary>Host: a client joined / left / changed its cosmetics or devices: refresh the lobby data and the roster now.</summary>
    private static void OnSessionPlayersChanged()
    {
        CoopLobbyManager.PublishFreeSlots(ComputeFreeOnlineSlots());
        BroadcastRoster();
    }

    private static void BroadcastRoster()
    {
        if (!IsOnlineHost || connectedClients.Count == 0) return;
        byte[] packet = CoopRosterCodec.Serialize(BuildRoster());
        foreach (var client in connectedClients.Values)
            SendPacket(client.SteamId, packet, CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
    }

    /// <summary>
    /// Host: every player of the session in slot order. Host-PC players (P1 and its local co-op players) have no ping;
    /// the players of a client PC share that PC's ping and report the device chosen on that PC.
    /// </summary>
    internal static List<RosterEntry> BuildRoster()
    {
        List<RosterEntry> list = new List<RosterEntry>();
        int localMax = CoopGameConfig.IsCoopEnabled ? Mathf.Clamp(CoopGameConfig.PlayerCount, 1, 4) : 1;
        for (int i = 0; i < 4; i++)
        {
            PlayerSlotConfig cfg = CoopGameConfig.Slots[i];
            RemoteClientSession owner = i > 0 ? slotClients[i] : null;
            RosterEntry e = new RosterEntry
            {
                Slot = (byte)i,
                Name = CoopGameConfig.SanitizePlayerName(cfg.Name, $"Jugador {i + 1}"),
                ColorIndex = (byte)Mathf.Clamp(cfg.ColorIndex, 0, CoopGameConfig.Palette.Length - 1)
            };
            if (owner != null)
            {
                byte dev = owner.SlotDevices.TryGetValue(i, out byte d) ? d : (byte)OnlineLocalDevice.Auto;
                e.Device = CoopRosterCodec.FromOnlineDevice(dev, out e.PadNumber);
                e.IsHostPc = false;
                e.PcIndex = owner.PcIndex;
                e.PingMs = CoopRosterCodec.ClampPing(owner.PingMs);
            }
            else if (i == 0 || (i < localMax && cfg.Device != CoopDeviceType.Unassigned && cfg.Device != CoopDeviceType.RemoteSteam))
            {
                e.Device = HostLocalDevice(cfg.Device, out e.PadNumber);
                e.IsHostPc = true;
                e.PcIndex = 0;
                e.PingMs = RosterEntry.NoPing;
            }
            else continue;
            list.Add(e);
        }
        return list;
    }

    private static RosterDevice HostLocalDevice(CoopDeviceType device, out byte padNumber)
    {
        padNumber = 0;
        switch (device)
        {
            case CoopDeviceType.Keyboard: return RosterDevice.Keyboard;
            case CoopDeviceType.Gamepad1: padNumber = 1; return RosterDevice.Gamepad;
            case CoopDeviceType.Gamepad2: padNumber = 2; return RosterDevice.Gamepad;
            case CoopDeviceType.Gamepad3: padNumber = 3; return RosterDevice.Gamepad;
            case CoopDeviceType.Gamepad4: padNumber = 4; return RosterDevice.Gamepad;
        }
        return RosterDevice.None;
    }

    // =========================================================================
    // UTILIDADES DE ENVÍO STEAMWORKS P2P
    // =========================================================================

    public static bool SendPacket(CSteamID target, byte[] data, int channel, EP2PSend sendType)
    {
        if (_quitting) return false;
        if (!SteamManager.Initialized || target == CSteamID.Nil || data == null || data.Length == 0) return false;
        bool sent = SteamNetworking.SendP2PPacket(target, data, (uint)data.Length, sendType, channel);
        if (sent) CoopNetDiag.OnSend(channel, data[0], data.Length);
        else CoopNetDiag.OnSendFail(channel);
        return sent;
    }

    /// <summary>
    /// Limpia el estado de sesión (puppets, ranuras P2-P4, sesiones Steam). Debe llamarse
    /// antes de que LobbyConnectionState pase a Disconnected, porque depende de IsOnlineHost/IsOnlineClient.
    /// </summary>
    public static void ResetSessionState()
    {
        EnemySyncAttacksAudio.ResetAll();
        CoopPlayerVfxEvents.Reset();
        if (IsOnlineHost)
        {
            // Copia previa: DespawnGuestPlayerDynamically/HandleClientDisconnect no deben mutar la colección iterada
            List<RemoteClientSession> sessions = new List<RemoteClientSession>(connectedClients.Values);
            foreach (RemoteClientSession session in sessions)
            {
                try
                {
                    foreach (int slot in session.Slots)
                    {
                        CoopLocal.DespawnGuestPlayerDynamically(slot);
                        if (slot >= 0 && slot < 4) CoopGameConfig.Slots[slot].IsOnlineConnected = false;
                    }
                    if (!_quitting && SteamManager.Initialized)
                    {
                        SendPacket(session.SteamId, CoopNetworkProtocol.SerializeSimple(CoopPacketType.Disconnect), CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
                        SteamNetworking.CloseP2PSessionWithUser(session.SteamId);
                    }
                }
                catch (Exception ex)
                {
                    if (Main.CoopLocal != null)
                    {
                        Blasphemous.ModdingAPI.ModLog.Error($"[CoopNetwork] Error limpiando sesión de cliente {session.SteamId}: {ex.Message}", Main.CoopLocal);
                    }
                }
            }
            connectedClients.Clear();
            Array.Clear(slotClients, 0, slotClients.Length);
            Array.Clear(slotInputs, 0, slotInputs.Length);
            nextPcIndex = 1;
            CoopClientMovement.ResetAll();
        }
        else if (IsOnlineClient)
        {
            try
            {
                CoopClientWorldSync.Instance.ClearPuppets();
            }
            catch (Exception ex)
            {
                if (Main.CoopLocal != null)
                {
                    Blasphemous.ModdingAPI.ModLog.Error($"[CoopNetwork] Error limpiando títeres de cliente: {ex.Message}", Main.CoopLocal);
                }
            }
            LocalAssignedSlots = new int[] { 1 };
            OnlineLocalPlayers.Clear();
            CoopClientMovement.ResetAll();
            Player2ProgressionSync.ResetClientState();
            if (_instance != null)
            {
                _instance.localInputSequence = 0;
                for (int g = 0; g < _instance.localInputGates.Length; g++) _instance.localInputGates[g].Reset();
            }
        }

        if (_instance != null)
        {
            _instance.lastClientReceivedTime = 0f;
        }
        HandshakeAccepted = false;
        CoopSessionRosterState.Clear();
    }

    private void OnApplicationQuit()
    {
        _quitting = true;
    }

    // While an online session is active (host or client) the game must keep running when the window loses focus or is paused.
    // Without this the host froze for minutes with a client connected. The previous value is restored when the session ends.
    private static bool runInBackgroundOverridden;
    private static bool savedRunInBackground;
    private static bool lastHasFocus = true;
    private static bool lastPaused;

    private static void ApplyRunInBackground()
    {
        if (IsOnlineActive)
        {
            if (!runInBackgroundOverridden)
            {
                savedRunInBackground = Application.runInBackground;
                runInBackgroundOverridden = true;
            }
            Application.runInBackground = true;
        }
        else if (runInBackgroundOverridden)
        {
            Application.runInBackground = savedRunInBackground;
            runInBackgroundOverridden = false;
        }
    }

    private static void LogNetDiag(string msg)
    {
        if (Main.CoopLocal != null) Blasphemous.ModdingAPI.ModLog.Info("[NetDiag] " + msg, Main.CoopLocal);
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (hasFocus != lastHasFocus)
        {
            lastHasFocus = hasFocus;
            LogNetDiag("focus=" + (hasFocus ? "true" : "false"));
        }
        ApplyRunInBackground();
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused != lastPaused)
        {
            lastPaused = paused;
            LogNetDiag("pause=" + (paused ? "true" : "false"));
        }
        ApplyRunInBackground();
    }

    private void OnDestroy()
    {
        if (_quitting) return;
        if (IsOnlineHost)
        {
            // Copia previa: evita reenviar Disconnect a sesiones ya cerradas por ResetSessionState
            List<RemoteClientSession> sessions = new List<RemoteClientSession>(connectedClients.Values);
            foreach (RemoteClientSession client in sessions)
            {
                SendPacket(client.SteamId, CoopNetworkProtocol.SerializeSimple(CoopPacketType.Disconnect), CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
                SteamNetworking.CloseP2PSessionWithUser(client.SteamId);
            }
            connectedClients.Clear();
            Array.Clear(slotClients, 0, slotClients.Length);
            Array.Clear(slotInputs, 0, slotInputs.Length);
        }
        else if (IsOnlineClient && CoopLobbyManager.HostSteamId != CSteamID.Nil)
        {
            SendPacket(CoopLobbyManager.HostSteamId, CoopNetworkProtocol.SerializeSimple(CoopPacketType.Disconnect), CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
            SteamNetworking.CloseP2PSessionWithUser(CoopLobbyManager.HostSteamId);
        }
    }
}
