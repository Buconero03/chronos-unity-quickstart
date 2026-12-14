using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace ChronosEngine.Unity
{
    /// <summary>
    /// Fase 48C/49A/Hardening: Manager autoritativo Drop-In per Unity 2021.3+/6 (ABI v4.3.0 / 0x00040300u).
    /// - Handshake asincrono AEAD ChaCha20-Poly1305 (non blocca mai il main thread)
    /// - Callback log nativa instradata su ConcurrentQueue lock-free (cap 64, drenata max 4/frame)
    /// - Fixed-timestep input/prediction sincronizzato al tickrate dello shard (60/128 Hz)
    /// - Cross-Shard Portal Hot-Swap automatico (7777 <-> 7778) con guardia anti-reload duplicati
    /// - Teardown deterministico in OnDestroy / OnApplicationQuit (Unity Editor Play/Stop safe)
    /// </summary>
    public class ChronosNetworkManager : MonoBehaviour
    {
        private const int kNativeLogQueueCap = 64;
        private const int kMaxLogsDrainedPerFrame = 4;

        private struct PendingNativeLog
        {
            public int Level;
            public string Message;
        }

        private struct PendingActionSlot
        {
            public uint Seq;
            public long SentTicks;
            public byte Buttons;
            public byte Active;
        }

        private const int kActionRingSize = 256;
        private static readonly double kStopwatchTicksToMs = 1000.0 / Stopwatch.Frequency;

        [Header("Server Connection")]
        public string serverHost = "204.168.236.120";
        public ushort serverPort = 7777;
        public string authSecret = "chronos-dev-secret";
        [Tooltip("0 = genera UID casuale all'avvio.")]
        public uint clientUid = 0;
        public uint connectTimeoutMs = 4500;
        public float interpDelayMs = 35.0f;
        public bool autoConnectOnStart = true;

        [Header("Collision & Cross-Shard Portals")]
        [Tooltip("Percorso relativo a Application.streamingAssetsPath (es. ChronosMaps/megacity_battlefield_3d.obj).")]
        public string mapObjRelativePath = "ChronosMaps/megacity_battlefield_3d.obj";
        public bool autoHandoffPortals = true;

        [Header("Coordinate Space (Chronos Z-Up -> Unity Y-Up)")]
        public float unitsPerMeter = 32.0f;

        public event Action<ushort, string> OnShardChanged;
        public event Action<ChronosClientCombatEvent> OnCombatEvent;
        public event Action<ChronosClientKillEvent> OnKillEvent;
        public event Action<uint, uint> OnDestructibleMaskChanged;
        public event Action<ChronosClientCustomMsg> OnCustomReliableMessage;

        public ChronosConnectionState ConnectionState { get; private set; } = ChronosConnectionState.Disconnected;
        public ChronosClientMetrics LatestMetrics { get; private set; }
        public ChronosClientScoreboard LatestScoreboard { get; private set; }
        public bool HasScoreboard { get; private set; }
        public ChronosPortalInfo CurrentPortal { get; private set; }
        public bool HasPortal { get; private set; }
        public uint DestructibleMask { get; private set; } = 0xFFFFFFFFu;
        public ushort LocalEntityId { get; private set; }
        public int DisconnectCount { get; private set; }
        public string ActiveHost => _activeHost;
        public ushort ActivePort => _activePort;
        public string ActiveMapFullPath => _activeMapFullPath;
        public ChronosClientEntityState[] SampledEntities => _entitiesBuf;
        public int SampledEntityCount { get; private set; }
        public ChronosClientProjectileState[] SampledProjectiles => _projectilesBuf;
        public int SampledProjectileCount { get; private set; }
        public float LastActionConfirmMs { get; private set; }
        public float ActionRttP50Ms { get; private set; }
        public float ActionRttP95Ms { get; private set; }
        public float ActionRttP99Ms { get; private set; }
        public int ActionRttSampleCount => _actionSampleCount;
        public float ConditionerLatencyMs { get; private set; }
        public float ConditionerJitterMs { get; private set; }
        public float ConditionerLossPct { get; private set; }

        private readonly PendingActionSlot[] _actionPendingRing = new PendingActionSlot[kActionRingSize];
        private int _actionPendingWriteIdx = 0;
        private readonly float[] _actionRttRing = new float[kActionRingSize];
        private readonly float[] _actionRttSortScratch = new float[kActionRingSize];
        private int _actionSampleWriteIdx = 0;
        private int _actionSampleCount = 0;
        private uint _prevReconsCount = 0;
        private uint _prevSnapshotsRx = 0;
        private long _lastActionStatsTicks = 0;

        private IntPtr _handle = IntPtr.Zero;
        private ChronosLogCallback _logDelegate; // Riferimento forte + GCHandle contro GC durante P/Invoke
        private GCHandle _logDelegateHandle;
        private readonly ChronosClientEntityState[] _entitiesBuf = new ChronosClientEntityState[256];
        private readonly ChronosClientProjectileState[] _projectilesBuf = new ChronosClientProjectileState[32];

        private static readonly ConcurrentQueue<PendingNativeLog> s_nativeLogQueue = new ConcurrentQueue<PendingNativeLog>();
        private static int s_nativeLogQueueCount = 0;

        private string _activeHost;
        private ushort _activePort;
        private uint _activeUid;
        private string _activeMapFullPath = "";
        private string _loadedBvhMapPath = "";
        private uint _clientTick = 1;
        private float _inputAccumSec = 0f;
        private double _startRealtimeMs = 0.0;
        private bool _pendingHandoffClaim = false;
        private byte[] _pendingTicketBytes = null;
        private ushort _pendingTicketLen = 0;
        private bool _isShuttingDown = false;

        // Input correnti impostati da ChronosPlayerController
        public float InputMoveX { get; set; }
        public float InputMoveY { get; set; }
        public float InputAimYawRad { get; set; }
        public float InputAimPitchRad { get; set; }
        public byte InputButtons { get; set; }

        public Vector3 ChronosToUnityPos(float cx, float cy, float cz)
        {
            float inv = 1.0f / Mathf.Max(0.001f, unitsPerMeter);
            return new Vector3(cx * inv, cz * inv, cy * inv);
        }

        public Vector3 UnityToChronosPos(Vector3 uPos)
        {
            return new Vector3(uPos.x * unitsPerMeter, uPos.z * unitsPerMeter, uPos.y * unitsPerMeter);
        }

        private string ResolveMapPath(string relOrMapName)
        {
            if (string.IsNullOrEmpty(relOrMapName)) return "";
            if (File.Exists(relOrMapName)) return Path.GetFullPath(relOrMapName);

            string direct = Path.Combine(Application.streamingAssetsPath, relOrMapName);
            if (File.Exists(direct)) return Path.GetFullPath(direct);

            string fileOnly = Path.GetFileName(relOrMapName);
            string inMaps = Path.Combine(Application.streamingAssetsPath, "ChronosMaps", fileOnly);
            if (File.Exists(inMaps)) return Path.GetFullPath(inMaps);

            if (fileOnly == "megacity_3d.obj")
            {
                string alt = Path.Combine(Application.streamingAssetsPath, "ChronosMaps", "megacity_battlefield_3d.obj");
                if (File.Exists(alt)) return Path.GetFullPath(alt);
            }
            return direct;
        }

        private void Awake()
        {
            // Hardening anti-freeze & prestazioni frame pacing
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Time.maximumDeltaTime = 0.05f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 120;
            Application.runInBackground = true;

            if (GetComponent<ChronosFlightRecorder>() == null && ChronosFlightRecorder.Instance == null)
            {
                gameObject.AddComponent<ChronosFlightRecorder>();
            }

            // Fase 49A: Override parametri da CLI (--host, --port, --secret, --map, --uid) o env CHRONOS_AUTH_SECRET
            string envSecret = Environment.GetEnvironmentVariable("CHRONOS_AUTH_SECRET");
            if (!string.IsNullOrEmpty(envSecret) && (string.IsNullOrEmpty(authSecret) || authSecret == "chronos-dev-secret" || authSecret.StartsWith("INSERISCI_")))
            {
                authSecret = envSecret;
            }

            string[] cliArgs = Environment.GetCommandLineArgs();
            for (int i = 0; i < cliArgs.Length; i++)
            {
                string a = cliArgs[i];
                if (a == "--host" && i + 1 < cliArgs.Length)
                {
                    serverHost = cliArgs[++i];
                }
                else if (a == "--port" && i + 1 < cliArgs.Length && ushort.TryParse(cliArgs[++i], out ushort parsedPort))
                {
                    serverPort = parsedPort;
                }
                else if (a == "--secret" && i + 1 < cliArgs.Length)
                {
                    authSecret = cliArgs[++i];
                }
                else if (a == "--map" && i + 1 < cliArgs.Length)
                {
                    mapObjRelativePath = cliArgs[++i];
                }
                else if (a == "--uid" && i + 1 < cliArgs.Length && uint.TryParse(cliArgs[++i], out uint parsedUid))
                {
                    clientUid = parsedUid;
                }
            }
        }

        private void Start()
        {
            ChronosNative.VerifyAbiOrThrow();
            _startRealtimeMs = Time.realtimeSinceStartupAsDouble * 1000.0;
            _activeHost = serverHost;
            _activePort = serverPort;
            _activeUid = clientUid != 0 ? clientUid : (uint)UnityEngine.Random.Range(20000, 900000);

            _handle = ChronosNative.chronos_client_create(_activeHost, _activePort, authSecret, _activeUid, interpDelayMs);
            if (_handle == IntPtr.Zero)
            {
                Debug.LogError("[ChronosEngine] Impossibile allocare handle nativo chronos_client.");
                return;
            }

            _logDelegate = OnNativeLog;
            _logDelegateHandle = GCHandle.Alloc(_logDelegate);
            ChronosNative.chronos_client_set_log_callback(_handle, _logDelegate, IntPtr.Zero);

            _activeMapFullPath = ResolveMapPath(mapObjRelativePath);
            LoadBvhMapOnce(_activeMapFullPath);

            if (autoConnectOnStart)
            {
                ChronosNative.chronos_client_connect_async(_handle, _activeHost, _activePort, _activeUid, authSecret, connectTimeoutMs);
                ConnectionState = ChronosConnectionState.Connecting;
                OnShardChanged?.Invoke(_activePort, _activeMapFullPath);
            }
        }

        public void ConnectTo(string host, ushort port, string secret)
        {
            if (_isShuttingDown || _handle == IntPtr.Zero) return;
            if (!string.IsNullOrEmpty(host)) serverHost = host;
            if (port != 0) serverPort = port;
            if (!string.IsNullOrEmpty(secret)) authSecret = secret;

            ChronosNative.chronos_client_disconnect(_handle);
            _activeHost = serverHost;
            _activePort = serverPort;
            HasPortal = false;
            DestructibleMask = 0xFFFFFFFFu;
            SampledEntityCount = 0;
            SampledProjectileCount = 0;
            ResetActionRttTracking();

            ChronosNative.chronos_client_connect_async(_handle, _activeHost, _activePort, _activeUid, authSecret, connectTimeoutMs);
            ConnectionState = ChronosConnectionState.Connecting;
            OnShardChanged?.Invoke(_activePort, _activeMapFullPath);
        }

        public void DisconnectClient()
        {
            if (_handle == IntPtr.Zero) return;
            ChronosNative.chronos_client_disconnect(_handle);
            ConnectionState = ChronosConnectionState.Disconnected;
            SampledEntityCount = 0;
            SampledProjectileCount = 0;
            HasPortal = false;
            ResetActionRttTracking();
        }

        public bool SendCustomReliable(ushort channelId, ushort targetSession, byte[] data, ushort len)
        {
            if (_isShuttingDown || _handle == IntPtr.Zero || ConnectionState != ChronosConnectionState.Connected) return false;
            if (data == null || len == 0 || len > data.Length || len > 512) return false;
            return ChronosNative.chronos_client_send_custom_reliable(_handle, channelId, targetSession, data, len) != 0;
        }

        public void SetNetworkConditioner(float latencyMs, float jitterMs, float lossPct, uint seed = 1u)
        {
            ConditionerLatencyMs = Mathf.Max(0f, latencyMs);
            ConditionerJitterMs  = Mathf.Max(0f, jitterMs);
            ConditionerLossPct   = Mathf.Clamp(lossPct, 0f, 100f);
            if (_isShuttingDown || _handle == IntPtr.Zero) return;
            ChronosNative.chronos_client_set_net_conditioner(_handle, ConditionerLatencyMs, ConditionerJitterMs, ConditionerLossPct, seed);
        }

        private void LoadBvhMapOnce(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return;
            if (string.Equals(_loadedBvhMapPath, fullPath, StringComparison.OrdinalIgnoreCase)) return;

            var rec = ChronosFlightRecorder.Instance;
            long t0 = rec != null ? rec.BeginPhase(ChronosFlightPhase.ObjBuild) : 0;
            ChronosNative.chronos_client_load_map_obj(_handle, fullPath);
            _loadedBvhMapPath = fullPath;
            if (rec != null) rec.EndPhase(ChronosFlightPhase.ObjBuild, t0);
        }

        // Invocabile anche dal thread I/O nativo: MAI chiamare UnityEngine.Debug.Log direttamente qui!
        private static void OnNativeLog(int level, IntPtr msgPtr, IntPtr userData)
        {
            ChronosFlightRecorder.Instance?.AddNativeLogCallback();
            if (Volatile.Read(ref s_nativeLogQueueCount) >= kNativeLogQueueCap)
            {
                return;
            }
            string msg = msgPtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(msgPtr) : "";
            Interlocked.Increment(ref s_nativeLogQueueCount);
            s_nativeLogQueue.Enqueue(new PendingNativeLog { Level = level, Message = msg });
        }

        private static void DrainNativeLogsOnMainThread()
        {
            var rec = ChronosFlightRecorder.Instance;
            long t0 = rec != null ? rec.BeginPhase(ChronosFlightPhase.NativeLogDrain) : 0;
            int drained = 0;
            while (drained < kMaxLogsDrainedPerFrame && s_nativeLogQueue.TryDequeue(out PendingNativeLog entry))
            {
                Interlocked.Decrement(ref s_nativeLogQueueCount);
                drained++;
                switch ((ChronosLogLevel)entry.Level)
                {
                    case ChronosLogLevel.Error: Debug.LogError($"[ChronosNative] {entry.Message}"); break;
                    case ChronosLogLevel.Warn:  Debug.LogWarning($"[ChronosNative] {entry.Message}"); break;
                    default:                    Debug.Log($"[ChronosNative] {entry.Message}"); break;
                }
            }
            if (rec != null) rec.EndPhase(ChronosFlightPhase.NativeLogDrain, t0);
        }

        private void Update()
        {
            DrainNativeLogsOnMainThread();
            if (_isShuttingDown || _handle == IntPtr.Zero) return;

            var rec = ChronosFlightRecorder.Instance;
            double nowMs = Time.realtimeSinceStartupAsDouble * 1000.0 - _startRealtimeMs;

            // 1. NativePoll
            long pollStart = rec != null ? rec.BeginPhase(ChronosFlightPhase.NativePoll) : 0;
            int packets = ChronosNative.chronos_client_poll(_handle, nowMs);
            if (rec != null)
            {
                rec.AddNativePackets(packets);
                rec.EndPhase(ChronosFlightPhase.NativePoll, pollStart);
            }

            var prevState = ConnectionState;
            ConnectionState = (ChronosConnectionState)ChronosNative.chronos_client_get_connection_state(_handle);

            if (prevState == ChronosConnectionState.Connected && ConnectionState != ChronosConnectionState.Connected && !_isShuttingDown)
            {
                DisconnectCount++;
            }

            if (prevState != ChronosConnectionState.Connected && ConnectionState == ChronosConnectionState.Connected)
            {
                LocalEntityId = ChronosNative.chronos_client_get_local_entity_id(_handle);
                if (_pendingHandoffClaim && _pendingTicketBytes != null && _pendingTicketLen > 0)
                {
                    ChronosNative.chronos_client_send_handoff_claim(_handle, _pendingTicketBytes, _pendingTicketLen);
                    _pendingHandoffClaim = false;
                    _pendingTicketBytes = null;
                    _pendingTicketLen = 0;
                    Debug.Log($"[ChronosEngine] Handoff Claim (0xA6) inviato su {_activeHost}:{_activePort}.");
                }
            }

            if (ConnectionState != ChronosConnectionState.Connected) return;

            // 2. Cross-Shard Portal Handoff automatico (0xA4 -> disconnect -> reload BVH -> connect_async -> 0xA6)
            if (autoHandoffPortals && ChronosNative.chronos_client_pop_handoff(_handle, out ChronosShardHandoff ho) != 0)
            {
                PerformSeamlessShardHandoff(ho);
                return;
            }

            // 3. NativeStep: Fixed-Timestep Input & Prediction (adattato al tickrate dello shard: 60 Hz o 128 Hz)
            long stepStart = rec != null ? rec.BeginPhase(ChronosFlightPhase.NativeStep) : 0;
            ChronosNative.chronos_client_get_metrics(_handle, out ChronosClientMetrics m);
            LatestMetrics = m;
            float targetHz = (m.sv_tickrate_hz >= 20 && m.sv_tickrate_hz <= 144) ? (float)m.sv_tickrate_hz : 60.0f;
            float fixedDt = 1.0f / targetHz;

            int stepsExecuted = 0;
            _inputAccumSec = Mathf.Min(_inputAccumSec + Time.deltaTime, fixedDt * 4.0f);
            while (_inputAccumSec >= fixedDt && stepsExecuted < 4)
            {
                _inputAccumSec -= fixedDt;
                var inp = new ChronosClientInput
                {
                    client_tick = _clientTick++,
                    move_x = InputMoveX,
                    move_y = InputMoveY,
                    aim_yaw = InputAimYawRad,
                    aim_pitch = InputAimPitchRad,
                    buttons = InputButtons
                };
                long sendTicks = Stopwatch.GetTimestamp();
                ChronosNative.chronos_client_send_input(_handle, ref inp);
                RecordSentActionProbe(inp.client_tick, inp.buttons, sendTicks);
                stepsExecuted++;
            }
            if (rec != null)
            {
                rec.AddFixedSteps(stepsExecuted);
                rec.EndPhase(ChronosFlightPhase.NativeStep, stepStart);
            }

            // 4. NativeSnapshot: campiona entita interpolate, proiettili, portale, barriere e combat/kill events
            long snapStart = rec != null ? rec.BeginPhase(ChronosFlightPhase.NativeSnapshot) : 0;
            SampledEntityCount = ChronosNative.chronos_client_sample_interpolated(
                _handle, nowMs, _entitiesBuf, (uint)_entitiesBuf.Length);
            SampledProjectileCount = ChronosNative.chronos_client_get_projectiles(
                _handle, _projectilesBuf, (uint)_projectilesBuf.Length);

            if (ChronosNative.chronos_client_get_portal_info(_handle, out ChronosPortalInfo pInfo) != 0 && pInfo.active != 0)
            {
                HasPortal = true;
                CurrentPortal = pInfo;
            }
            else
            {
                HasPortal = false;
            }

            uint newMask = ChronosNative.chronos_client_get_destructible_mask(_handle);
            if (newMask != DestructibleMask)
            {
                uint prevMask = DestructibleMask;
                DestructibleMask = newMask;
                OnDestructibleMaskChanged?.Invoke(prevMask, newMask);
            }

            int combatCap = 16;
            bool localFireConfirmed = false;
            while (combatCap-- > 0 && ChronosNative.chronos_client_pop_combat_event(_handle, out ChronosClientCombatEvent ce) != 0)
            {
                if (ce.shooter_id == LocalEntityId) localFireConfirmed = true;
                OnCombatEvent?.Invoke(ce);
            }
            ProcessActionConfirmations(m, localFireConfirmed, Stopwatch.GetTimestamp());
            int killCap = 16;
            while (killCap-- > 0 && ChronosNative.chronos_client_pop_kill_event(_handle, out ChronosClientKillEvent ke) != 0)
                OnKillEvent?.Invoke(ke);

            int customCap = 32;
            while (customCap-- > 0 && ChronosNative.chronos_client_pop_custom_reliable(_handle, out ChronosClientCustomMsg cm) != 0)
                OnCustomReliableMessage?.Invoke(cm);

            if (ChronosNative.chronos_client_get_scoreboard(_handle, out ChronosClientScoreboard sb) != 0)
            {
                LatestScoreboard = sb;
                HasScoreboard = true;
            }

            if (rec != null) rec.EndPhase(ChronosFlightPhase.NativeSnapshot, snapStart);
        }

        private void ResetActionRttTracking()
        {
            for (int i = 0; i < kActionRingSize; i++) _actionPendingRing[i].Active = 0;
            _actionPendingWriteIdx = 0;
            _actionSampleWriteIdx = 0;
            _actionSampleCount = 0;
            _prevReconsCount = 0;
            _prevSnapshotsRx = 0;
            LastActionConfirmMs = 0f;
            ActionRttP50Ms = 0f;
            ActionRttP95Ms = 0f;
            ActionRttP99Ms = 0f;
        }

        private void RecordSentActionProbe(uint seq, byte buttons, long sentTicks)
        {
            bool isAction = (buttons & 0x03) != 0; // FIRE (0x01) o JUMP (0x02)
            if (!isAction && (seq % 8u) != 0u) return;

            _actionPendingRing[_actionPendingWriteIdx] = new PendingActionSlot
            {
                Seq = seq,
                SentTicks = sentTicks,
                Buttons = buttons,
                Active = 1
            };
            _actionPendingWriteIdx = (_actionPendingWriteIdx + 1) % kActionRingSize;
        }

        private void PushActionConfirmSample(float ms, long nowTicks)
        {
            if (!float.IsFinite(ms) || ms < 0.05f || ms > 2000f) return;
            LastActionConfirmMs = ms;
            _actionRttRing[_actionSampleWriteIdx] = ms;
            _actionSampleWriteIdx = (_actionSampleWriteIdx + 1) % kActionRingSize;
            if (_actionSampleCount < kActionRingSize) _actionSampleCount++;

            if ((nowTicks - _lastActionStatsTicks) * kStopwatchTicksToMs >= 250.0 || _actionSampleCount <= 4)
            {
                _lastActionStatsTicks = nowTicks;
                Array.Copy(_actionRttRing, _actionRttSortScratch, _actionSampleCount);
                Array.Sort(_actionRttSortScratch, 0, _actionSampleCount);
                ActionRttP50Ms = _actionRttSortScratch[Math.Min(_actionSampleCount - 1, (_actionSampleCount * 50) / 100)];
                ActionRttP95Ms = _actionRttSortScratch[Math.Min(_actionSampleCount - 1, (_actionSampleCount * 95) / 100)];
                ActionRttP99Ms = _actionRttSortScratch[Math.Min(_actionSampleCount - 1, (_actionSampleCount * 99) / 100)];
            }
        }

        private void ProcessActionConfirmations(ChronosClientMetrics m, bool localFireConfirmed, long nowTicks)
        {
            bool snapshotAcked = (m.recons_count > _prevReconsCount) || (m.snapshots_rx > _prevSnapshotsRx);
            _prevReconsCount = m.recons_count;
            _prevSnapshotsRx = m.snapshots_rx;

            if (!snapshotAcked && !localFireConfirmed) return;

            float wireRtt = m.wire_rtt_ms > 0.01f ? m.wire_rtt_ms : m.rtt_ms;
            float floorMs = wireRtt > 0.5f ? Mathf.Max(0.25f, wireRtt - m.jitter_ms * 0.5f) : 0.15f;

            for (int i = 0; i < kActionRingSize; i++)
            {
                if (_actionPendingRing[i].Active == 0) continue;
                float elapsedMs = (float)((nowTicks - _actionPendingRing[i].SentTicks) * kStopwatchTicksToMs);
                if (elapsedMs > 1500f)
                {
                    _actionPendingRing[i].Active = 0;
                    continue;
                }
                bool isFire = (_actionPendingRing[i].Buttons & 0x01) != 0;
                if ((localFireConfirmed && isFire && elapsedMs >= floorMs * 0.75f) || (snapshotAcked && elapsedMs >= floorMs))
                {
                    _actionPendingRing[i].Active = 0;
                    PushActionConfirmSample(elapsedMs, nowTicks);
                }
            }
        }

        private void PerformSeamlessShardHandoff(ChronosShardHandoff ho)
        {
            string dstHost = (string.IsNullOrEmpty(ho.target_host) || ho.target_host == "same") ? _activeHost : ho.target_host;
            ushort dstPort = ho.target_port != 0 ? ho.target_port : _activePort;
            Debug.Log($"[ChronosEngine] Seamless Portal Handoff -> {dstHost}:{dstPort} ({ho.target_label}, map={ho.target_map})");

            ChronosNative.chronos_client_disconnect(_handle);
            _activeHost = dstHost;
            _activePort = dstPort;
            HasPortal = false;
            DestructibleMask = 0xFFFFFFFFu;
            SampledEntityCount = 0;
            SampledProjectileCount = 0;
            ResetActionRttTracking();

            string nextMap = ResolveMapPath(!string.IsNullOrEmpty(ho.target_map)
                ? ho.target_map
                : (dstPort == 7778 ? "ChronosMaps/bastion_arena_3d.obj" : "ChronosMaps/megacity_battlefield_3d.obj"));
            if (!string.IsNullOrEmpty(nextMap) && File.Exists(nextMap))
            {
                _activeMapFullPath = nextMap;
                LoadBvhMapOnce(_activeMapFullPath);
            }

            if (ho.ticket != null && ho.ticket_len > 0)
            {
                _pendingTicketBytes = new byte[ho.ticket_len];
                Array.Copy(ho.ticket, _pendingTicketBytes, ho.ticket_len);
                _pendingTicketLen = ho.ticket_len;
                _pendingHandoffClaim = true;
            }

            ChronosNative.chronos_client_connect_async(_handle, _activeHost, _activePort, _activeUid, authSecret, connectTimeoutMs);
            ConnectionState = ChronosConnectionState.Connecting;
            OnShardChanged?.Invoke(_activePort, _activeMapFullPath);
        }

        private void ShutdownNative()
        {
            if (_isShuttingDown) return;
            _isShuttingDown = true;
            if (_handle != IntPtr.Zero)
            {
                ChronosNative.chronos_client_set_log_callback(_handle, null, IntPtr.Zero);
                ChronosNative.chronos_client_disconnect(_handle);
                ChronosNative.chronos_client_destroy(_handle);
                _handle = IntPtr.Zero;
            }
            if (_logDelegateHandle.IsAllocated)
            {
                _logDelegateHandle.Free();
            }
            _logDelegate = null;
            ConnectionState = ChronosConnectionState.Disconnected;
        }

        private void OnDestroy() => ShutdownNative();
        private void OnApplicationQuit() => ShutdownNative();
    }
}
