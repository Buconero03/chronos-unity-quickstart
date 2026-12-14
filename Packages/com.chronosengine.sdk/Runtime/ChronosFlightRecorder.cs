using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace ChronosEngine.Unity
{
    public enum ChronosFlightPhase : int
    {
        Idle           = 0,
        NativePoll     = 1,
        NativeStep     = 2,
        NativeSnapshot = 3,
        WorldRender    = 4,
        ObjBuild       = 5,
        HudOnGui       = 6,
        NativeLogDrain = 7,
        VerifyCapture  = 8
    }

    /// <summary>
    /// Runtime Flight Recorder + Background Hang Watchdog per ChronosUnityClient.
    /// - Breadcrumb lock-free sul Main Thread (zero allocazioni per frame)
    /// - Thread watchdog in background (IsBackground = true) che campiona ogni 200 ms,
    ///   scrive telemetria ogni 1000 ms in flight_recorder.jsonl e segnala immediatamente
    ///   HANG_DETECTED se il Main Thread non aggiorna il battito per oltre 250 ms.
    /// - Supporta la modalita di verifica automatica CLI (--verify-out <dir> --verify-ms <ms>)
    ///   con cattura di verify_frame_1.png e verify_frame_2.png.
    /// </summary>
    public class ChronosFlightRecorder : MonoBehaviour
    {
        public static ChronosFlightRecorder Instance { get; private set; }

        public ChronosNetworkManager networkManager;
        public MonoBehaviour worldRenderer;
        public ChronosNetgraphOverlay netgraphOverlay;
        public MonoBehaviour playerController;

        public Func<bool> ArenaReadyProvider;
        public Func<int> ActiveRendererCountProvider;

        private static readonly string[] kPhaseNames =
        {
            "Idle",
            "NativePoll",
            "NativeStep",
            "NativeSnapshot",
            "WorldRender",
            "ObjBuild",
            "HudOnGui",
            "NativeLogDrain",
            "VerifyCapture"
        };

        private static readonly double kTicksToMs = 1000.0 / Stopwatch.Frequency;
        private static readonly double kTicksToUs = 1000000.0 / Stopwatch.Frequency;

        // Lock-free Main Thread breadcrumbs & counters
        private int _currentPhase = (int)ChronosFlightPhase.Idle;
        private long _startTimestamp;
        private long _gameplayStartTicks;
        private long _lastHeartbeatTicks;
        private long _frameCount;
        private long _fixedStepCount;
        private long _nativePackets;
        private long _nativeLogCallbacks;
        private long _materialAllocs;
        private long _maxPhaseUs;
        private long _maxFrameUs;
        private long _maxFramePostWarmupUs;
        private long _lastFrameTicks;
        private int _fpsWindowFrames;
        private long _fpsWindowStartTicks;

        // Cached telemetry written by Main Thread, read by Watchdog Thread (never calls Unity APIs off-thread)
        private int _cachedConnected;
        private int _cachedRenderers;
        private int _cachedInvalidShaders;
        private int _cachedOvrTot;
        private int _cachedOvrDelta10s;
        private int _cachedDisconnects;
        private long _cachedFpsMilli;
        private long _cachedGcKb;
        private long _cachedRttMicro;
        private long _cachedSvP99Micro;
        private long _cachedBwInMicro;
        private long _cachedReconP50Micro;
        private long _cachedReconP99Micro;
        private long _cachedReconMaxMicro;
        private long _cachedActionRttP50Micro;
        private long _cachedActionRttP95Micro;
        private long _cachedActionRttP99Micro;
        private string _cachedGrade = "INIT";
        private double _lastShaderAuditSec = -10.0;

        // Ring buffer ReconErr per P50 / P99 senza allocazioni per frame
        private readonly float[] _reconRing = new float[1024];
        private readonly float[] _reconSortScratch = new float[1024];
        private int _reconWriteIdx = 0;
        private int _reconCount = 0;
        private double _lastReconStatsSec = -1.0;

        // Background watchdog state
        private Thread _watchdogThread;
        private ManualResetEventSlim _stopEvent;
        private volatile bool _watchdogRunning;
        private volatile bool _watchdogArmed;
        private string _logFilePath = "";

        // CLI automated verification mode (--verify-out, --verify-ms, --auto-verify, --screenshot-prefix)
        private string _verifyOutDir = "";
        private string _screenshotPrefix = "verify_frame";
        private int _verifyDurationMs = 0;
        private bool _capturedFrame1 = false;
        private bool _capturedFrame2 = false;
        private int _captureGraceFrames = 0;
        private bool _quitRequested = false;

        public bool IsVerifyMode => _verifyDurationMs > 0;
        public float VerifyElapsedSec
        {
            get
            {
                long anchor = Volatile.Read(ref _gameplayStartTicks);
                if (anchor <= 0) anchor = _startTimestamp;
                return anchor > 0 ? (float)((Stopwatch.GetTimestamp() - anchor) / (double)Stopwatch.Frequency) : 0f;
            }
        }
        public int VerifyDurationMs => _verifyDurationMs;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;

            long now = Stopwatch.GetTimestamp();
            _startTimestamp = now;
            _gameplayStartTicks = 0;
            _lastHeartbeatTicks = now;
            _lastFrameTicks = now;
            _fpsWindowStartTicks = now;

            ParseVerifyArgs();
            StartWatchdog();
        }

        private void Start()
        {
#if UNITY_2023_1_OR_NEWER
            if (networkManager == null) networkManager = GetComponent<ChronosNetworkManager>() ?? FindFirstObjectByType<ChronosNetworkManager>();
            if (netgraphOverlay == null) netgraphOverlay = GetComponent<ChronosNetgraphOverlay>() ?? FindFirstObjectByType<ChronosNetgraphOverlay>();
#else
            if (networkManager == null) networkManager = GetComponent<ChronosNetworkManager>() ?? FindObjectOfType<ChronosNetworkManager>();
            if (netgraphOverlay == null) netgraphOverlay = GetComponent<ChronosNetgraphOverlay>() ?? FindObjectOfType<ChronosNetgraphOverlay>();
#endif
            Volatile.Write(ref _lastHeartbeatTicks, Stopwatch.GetTimestamp());
        }

        private void ParseVerifyArgs()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--verify-out" && i + 1 < args.Length)
                {
                    _verifyOutDir = args[++i];
                }
                else if (a == "--verify-ms" && i + 1 < args.Length && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms))
                {
                    _verifyDurationMs = Math.Max(0, ms);
                }
                else if (a == "--screenshot-prefix" && i + 1 < args.Length)
                {
                    string pref = args[++i];
                    if (!string.IsNullOrWhiteSpace(pref)) _screenshotPrefix = pref;
                }
                else if (a == "--auto-verify")
                {
                    if (_verifyDurationMs <= 0) _verifyDurationMs = 15000;
                }
            }

            if (!string.IsNullOrWhiteSpace(_verifyOutDir))
            {
                try
                {
                    Directory.CreateDirectory(_verifyOutDir);
                    _logFilePath = Path.Combine(_verifyOutDir, "flight_recorder.jsonl");
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[ChronosFlightRecorder] Impossibile creare --verify-out '{_verifyOutDir}': {ex.Message}");
                }
            }
        }

        private void StartWatchdog()
        {
            if (string.IsNullOrEmpty(_logFilePath)) return;
            if (_watchdogRunning) return;

            _stopEvent = new ManualResetEventSlim(false);
            _watchdogRunning = true;
            _watchdogThread = new Thread(WatchdogLoop)
            {
                Name = "ChronosFlightWatchdog",
                IsBackground = true
            };
            _watchdogThread.Start();
        }

        public long BeginPhase(ChronosFlightPhase phase)
        {
            long now = Stopwatch.GetTimestamp();
            Volatile.Write(ref _currentPhase, (int)phase);
            Volatile.Write(ref _lastHeartbeatTicks, now);
            return now;
        }

        public void EndPhase(ChronosFlightPhase phase, long startTicks)
        {
            long now = Stopwatch.GetTimestamp();
            long elapsedUs = (long)((now - startTicks) * kTicksToUs);
            if (elapsedUs > 0) UpdateMax(ref _maxPhaseUs, elapsedUs);
            Volatile.Write(ref _currentPhase, (int)ChronosFlightPhase.Idle);
            Volatile.Write(ref _lastHeartbeatTicks, now);
        }

        public void TouchHeartbeat()
        {
            Volatile.Write(ref _lastHeartbeatTicks, Stopwatch.GetTimestamp());
        }

        public void AddFixedSteps(int count)
        {
            if (count > 0) Interlocked.Add(ref _fixedStepCount, count);
        }

        public void AddNativePackets(int count)
        {
            if (count > 0) Interlocked.Add(ref _nativePackets, count);
        }

        public void AddNativeLogCallback()
        {
            Interlocked.Increment(ref _nativeLogCallbacks);
        }

        public void AddMaterialAlloc()
        {
            Interlocked.Increment(ref _materialAllocs);
        }

        public void UpdateTelemetrySnapshot(
            bool connected,
            float rttMs,
            float svP99Ms,
            int ovrTot,
            int ovrDelta10s,
            string grade,
            int rendererCount)
        {
            Volatile.Write(ref _cachedConnected, connected ? 1 : 0);
            Volatile.Write(ref _cachedRttMicro, (long)(Mathf.Max(0f, rttMs) * 1000f));
            Volatile.Write(ref _cachedSvP99Micro, (long)(Mathf.Max(0f, svP99Ms) * 1000f));
            Volatile.Write(ref _cachedOvrTot, ovrTot);
            Volatile.Write(ref _cachedOvrDelta10s, ovrDelta10s);
            Volatile.Write(ref _cachedRenderers, rendererCount);
            if (!string.IsNullOrEmpty(grade))
            {
                Volatile.Write(ref _cachedGrade, grade);
            }
        }

        private static void UpdateMax(ref long target, long candidate)
        {
            long cur = Volatile.Read(ref target);
            while (candidate > cur)
            {
                long prev = Interlocked.CompareExchange(ref target, candidate, cur);
                if (prev == cur) break;
                cur = prev;
            }
        }

        private static int CountInvalidShadersInScene()
        {
            int invalid = 0;
#if UNITY_2023_1_OR_NEWER
            Renderer[] allRenderers = FindObjectsByType<Renderer>(FindObjectsSortMode.None);
#else
            Renderer[] allRenderers = FindObjectsOfType<Renderer>();
#endif
            for (int i = 0; i < allRenderers.Length; i++)
            {
                Renderer r = allRenderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                Material[] mats = r.sharedMaterials;
                if (mats == null || mats.Length == 0)
                {
                    invalid++;
                    continue;
                }
                for (int m = 0; m < mats.Length; m++)
                {
                    Material mat = mats[m];
                    if (mat == null || mat.shader == null || !mat.shader.isSupported || mat.shader.name == "Hidden/InternalErrorShader")
                    {
                        invalid++;
                    }
                }
            }
            return invalid;
        }

        private void Update()
        {
            long now = Stopwatch.GetTimestamp();
            Volatile.Write(ref _lastHeartbeatTicks, now);
            long fCount = Interlocked.Increment(ref _frameCount);

            // Ancora il timer di gameplay e arma il watchdog dal frame 3 e dopo il caricamento iniziale della mesh arena
            bool arenaLoaded = ArenaReadyProvider == null || ArenaReadyProvider();
            if (!_watchdogArmed && fCount >= 3 && arenaLoaded)
            {
                Volatile.Write(ref _gameplayStartTicks, now);
                _lastFrameTicks = now;
                _fpsWindowStartTicks = now;
                _fpsWindowFrames = 0;
                _watchdogArmed = true;
            }

            long frameUs = (long)((now - _lastFrameTicks) * kTicksToUs);
            _lastFrameTicks = now;
            long gpAnchor = Volatile.Read(ref _gameplayStartTicks);
            double gameplayMs = gpAnchor > 0 ? (now - gpAnchor) * kTicksToMs : 0.0;
            if (frameUs > 0 && frameUs < 60000000L && fCount >= 3)
            {
                UpdateMax(ref _maxFrameUs, frameUs);
                if (_captureGraceFrames > 0)
                {
                    _captureGraceFrames--;
                }
                else if (gameplayMs >= 2000.0)
                {
                    UpdateMax(ref _maxFramePostWarmupUs, frameUs);
                }
            }

            // Audit leggero shader non validi ogni 4 secondi (zero allocazioni per frame)
            double gpSec = gameplayMs * 0.001;
            if (gpAnchor > 0 && (gpSec - _lastShaderAuditSec) >= 4.0)
            {
                _lastShaderAuditSec = gpSec;
                Volatile.Write(ref _cachedInvalidShaders, CountInvalidShadersInScene());
            }

            _fpsWindowFrames++;
            double fpsWinSec = (now - _fpsWindowStartTicks) / (double)Stopwatch.Frequency;
            if (fpsWinSec >= 0.5)
            {
                double fps = _fpsWindowFrames / fpsWinSec;
                Volatile.Write(ref _cachedFpsMilli, (long)(fps * 1000.0));
                Volatile.Write(ref _cachedGcKb, GC.GetTotalMemory(false) / 1024L);
                _fpsWindowFrames = 0;
                _fpsWindowStartTicks = now;
            }

            if (networkManager != null)
            {
                var m = networkManager.LatestMetrics;
                int ovrDelta = netgraphOverlay != null ? netgraphOverlay.CurrentOvrDelta10s : 0;
                string grade = netgraphOverlay != null ? netgraphOverlay.CurrentGrade : "INIT";
                int renderers = ActiveRendererCountProvider != null ? ActiveRendererCountProvider() : 0;
                bool isConn = networkManager.ConnectionState == ChronosConnectionState.Connected;
                UpdateTelemetrySnapshot(
                    isConn,
                    m.wire_rtt_ms > 0.01f ? m.wire_rtt_ms : m.rtt_ms,
                    m.sv_tick_p99_ms,
                    m.sv_overruns,
                    ovrDelta,
                    grade,
                    renderers
                );
                Volatile.Write(ref _cachedBwInMicro, (long)(Mathf.Max(0f, m.rx_kbps) * 1000f));
                Volatile.Write(ref _cachedDisconnects, networkManager.DisconnectCount);
                Volatile.Write(ref _cachedReconMaxMicro, (long)(Mathf.Max(0f, m.max_recon_error_px) * 1000f));
                Volatile.Write(ref _cachedActionRttP50Micro, (long)(Mathf.Max(0f, networkManager.ActionRttP50Ms) * 1000f));
                Volatile.Write(ref _cachedActionRttP95Micro, (long)(Mathf.Max(0f, networkManager.ActionRttP95Ms) * 1000f));
                Volatile.Write(ref _cachedActionRttP99Micro, (long)(Mathf.Max(0f, networkManager.ActionRttP99Ms) * 1000f));
                if (isConn && float.IsFinite(m.last_recon_error_px))
                {
                    _reconRing[_reconWriteIdx] = Mathf.Max(0f, m.last_recon_error_px);
                    _reconWriteIdx = (_reconWriteIdx + 1) % _reconRing.Length;
                    if (_reconCount < _reconRing.Length) _reconCount++;
                }
                if (_reconCount > 0 && (gpSec - _lastReconStatsSec) >= 0.5)
                {
                    _lastReconStatsSec = gpSec;
                    Array.Copy(_reconRing, _reconSortScratch, _reconCount);
                    Array.Sort(_reconSortScratch, 0, _reconCount);
                    float p50 = _reconSortScratch[_reconCount / 2];
                    float p99 = _reconSortScratch[Math.Min(_reconCount - 1, (_reconCount * 99) / 100)];
                    Volatile.Write(ref _cachedReconP50Micro, (long)(p50 * 1000f));
                    Volatile.Write(ref _cachedReconP99Micro, (long)(p99 * 1000f));
                }
            }

            // Automated Visual Verification & Screenshot Capture (misurato su 15s effettivi di gameplay live)
            if (_verifyDurationMs > 0 && gpAnchor > 0 && !_quitRequested && !string.IsNullOrEmpty(_verifyOutDir))
            {
                float frame1Ms = Math.Min(5000f, _verifyDurationMs * 0.35f);
                float frame2Ms = Math.Min(11500f, _verifyDurationMs * 0.75f);
                bool arenaReady = ArenaReadyProvider == null || ArenaReadyProvider() || gameplayMs >= frame1Ms + 3000.0;

                if (!_capturedFrame1 && arenaReady && gameplayMs >= frame1Ms)
                {
                    _capturedFrame1 = true;
                    _captureGraceFrames = 6;
                    long capStart = BeginPhase(ChronosFlightPhase.VerifyCapture);
                    string p1 = Path.Combine(_verifyOutDir, _screenshotPrefix + "_1.png");
                    ScreenCapture.CaptureScreenshot(p1);
                    EndPhase(ChronosFlightPhase.VerifyCapture, capStart);
                }
                if (!_capturedFrame2 && arenaReady && gameplayMs >= frame2Ms)
                {
                    _capturedFrame2 = true;
                    _captureGraceFrames = 6;
                    long capStart = BeginPhase(ChronosFlightPhase.VerifyCapture);
                    string p2 = Path.Combine(_verifyOutDir, _screenshotPrefix + "_2.png");
                    ScreenCapture.CaptureScreenshot(p2);
                    EndPhase(ChronosFlightPhase.VerifyCapture, capStart);
                }

                if (gameplayMs >= _verifyDurationMs)
                {
                    string p2 = Path.Combine(_verifyOutDir, _screenshotPrefix + "_2.png");
                    bool frame2Ready = File.Exists(p2) || (gameplayMs >= _verifyDurationMs + 1500.0);
                    if (frame2Ready)
                    {
                        _quitRequested = true;
                        Application.Quit(0);
                    }
                }
            }
        }

        private void WatchdogLoop()
        {
            StreamWriter writer = null;
            try
            {
                var fs = new FileStream(_logFilePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                writer = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };

                long lastSampleTicks = Stopwatch.GetTimestamp();
                long lastHangTicks = 0;

                while (_watchdogRunning)
                {
                    if (_stopEvent.Wait(200))
                    {
                        break;
                    }

                    long now = Stopwatch.GetTimestamp();
                    double tsMs = (now - _startTimestamp) * kTicksToMs;
                    long hbTicks = Volatile.Read(ref _lastHeartbeatTicks);
                    double sinceHbMs = (now - hbTicks) * kTicksToMs;
                    int phaseIdx = Volatile.Read(ref _currentPhase);
                    string phaseName = (phaseIdx >= 0 && phaseIdx < kPhaseNames.Length) ? kPhaseNames[phaseIdx] : "Unknown";

                    // Rilevamento Hang immediato (> 250 ms, rate-limited a 1 riga ogni 500 ms)
                    if (_watchdogArmed && sinceHbMs > 250.0)
                    {
                        double sinceLastHangMs = lastHangTicks > 0 ? (now - lastHangTicks) * kTicksToMs : 10000.0;
                        if (sinceLastHangMs >= 500.0)
                        {
                            lastHangTicks = now;
                            string tsStr = tsMs.ToString("F0", CultureInfo.InvariantCulture);
                            string elStr = sinceHbMs.ToString("F1", CultureInfo.InvariantCulture);
                            writer.WriteLine("{\"event\":\"HANG_DETECTED\",\"ts_ms\":" + tsStr + ",\"stuck_phase\":\"" + phaseName + "\",\"elapsed_ms\":" + elStr + "}");
                        }
                    }

                    // Campione periodico ogni 1000 ms
                    if ((now - lastSampleTicks) * kTicksToMs >= 1000.0)
                    {
                        lastSampleTicks = now;
                        WriteSampleLine(writer, tsMs, phaseName);
                    }
                }

                // Flush campione finale alla chiusura
                long endNow = Stopwatch.GetTimestamp();
                int endPhaseIdx = Volatile.Read(ref _currentPhase);
                string endPhase = (endPhaseIdx >= 0 && endPhaseIdx < kPhaseNames.Length) ? kPhaseNames[endPhaseIdx] : "Idle";
                WriteSampleLine(writer, (endNow - _startTimestamp) * kTicksToMs, endPhase);
            }
            catch
            {
                // Non lanciare eccezioni dal thread background
            }
            finally
            {
                try { writer?.Flush(); writer?.Dispose(); } catch { }
            }
        }

        private void WriteSampleLine(StreamWriter writer, double tsMs, string phaseName)
        {
            double fps = Volatile.Read(ref _cachedFpsMilli) / 1000.0;
            double maxFrameMs = Volatile.Read(ref _maxFrameUs) / 1000.0;
            double maxFramePostWarmupMs = Volatile.Read(ref _maxFramePostWarmupUs) / 1000.0;
            double maxPhaseMs = Volatile.Read(ref _maxPhaseUs) / 1000.0;
            double gcMb = Volatile.Read(ref _cachedGcKb) / 1024.0;
            long fixedSteps = Interlocked.Read(ref _fixedStepCount);
            long nativePkts = Interlocked.Read(ref _nativePackets);
            long nativeLogs = Interlocked.Read(ref _nativeLogCallbacks);
            long matAllocs = Interlocked.Read(ref _materialAllocs);
            int renderers = Volatile.Read(ref _cachedRenderers);
            int invalidShaders = Volatile.Read(ref _cachedInvalidShaders);
            int connected = Volatile.Read(ref _cachedConnected);
            double rttMs = Volatile.Read(ref _cachedRttMicro) / 1000.0;
            double svP99Ms = Volatile.Read(ref _cachedSvP99Micro) / 1000.0;
            int ovrTot = Volatile.Read(ref _cachedOvrTot);
            int ovrDelta10s = Volatile.Read(ref _cachedOvrDelta10s);
            int disconnects = Volatile.Read(ref _cachedDisconnects);
            double bwInKbps = Volatile.Read(ref _cachedBwInMicro) / 1000.0;
            double reconP50 = Volatile.Read(ref _cachedReconP50Micro) / 1000.0;
            double reconP99 = Volatile.Read(ref _cachedReconP99Micro) / 1000.0;
            double reconMax = Volatile.Read(ref _cachedReconMaxMicro) / 1000.0;
            double actRttP50 = Volatile.Read(ref _cachedActionRttP50Micro) / 1000.0;
            double actRttP95 = Volatile.Read(ref _cachedActionRttP95Micro) / 1000.0;
            double actRttP99 = Volatile.Read(ref _cachedActionRttP99Micro) / 1000.0;
            string grade = Volatile.Read(ref _cachedGrade) ?? "INIT";

            writer.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{{\"event\":\"SAMPLE\",\"ts_ms\":{0:F0},\"fps\":{1:F1},\"max_frame_ms\":{2:F2},\"max_frame_post_warmup_ms\":{3:F2},\"max_phase_ms\":{4:F2},\"gc_mb\":{5:F2},\"phase\":\"{6}\",\"fixed_steps\":{7},\"native_packets\":{8},\"native_logs\":{9},\"material_allocs\":{10},\"renderers\":{11},\"invalid_shaders\":{12},\"connected\":{13},\"rtt_ms\":{14:F2},\"sv_p99_ms\":{15:F2},\"ovr_tot\":{16},\"ovr_delta_10s\":{17},\"grade\":\"{18}\",\"bw_in_kbps\":{19:F2},\"disconnect_count\":{20},\"recon_err_p50_px\":{21:F2},\"recon_err_p99_px\":{22:F2},\"recon_err_max_px\":{23:F2},\"action_rtt_p50_ms\":{24:F2},\"action_rtt_p95_ms\":{25:F2},\"action_rtt_p99_ms\":{26:F2} }}",
                tsMs, fps, maxFrameMs, maxFramePostWarmupMs, maxPhaseMs, gcMb, phaseName,
                fixedSteps, nativePkts, nativeLogs, matAllocs, renderers, invalidShaders,
                connected, rttMs, svP99Ms, ovrTot, ovrDelta10s, grade,
                bwInKbps, disconnects, reconP50, reconP99, reconMax,
                actRttP50, actRttP95, actRttP99
            ));
        }

        private void StopWatchdog()
        {
            if (!_watchdogRunning) return;
            _watchdogRunning = false;
            try { _stopEvent?.Set(); } catch { }
            try
            {
                if (_watchdogThread != null && _watchdogThread.IsAlive)
                {
                    _watchdogThread.Join(1000);
                }
            }
            catch { }
            try { _stopEvent?.Dispose(); } catch { }
            _stopEvent = null;
            _watchdogThread = null;
        }

        private void OnDestroy()
        {
            StopWatchdog();
            if (Instance == this) Instance = null;
        }

        private void OnApplicationQuit()
        {
            StopWatchdog();
        }
    }
}
