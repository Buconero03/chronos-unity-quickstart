using UnityEditor;
using UnityEngine;

namespace ChronosEngine.Unity.Editor
{
    /// <summary>
    /// Finestra dockable Unity Editor ("Window/ChronosEngine/Network Debugger") con telemetria live,
    /// barre di saturazione tick-budget server, grafico storico RTT e WAN Chaos Conditioner in 1 click.
    /// </summary>
    public class ChronosNetworkDebuggerWindow : EditorWindow
    {
        private const int kHistoryLen = 120;
        private readonly float[] _rttHistory = new float[kHistoryLen];
        private int _historyHead;
        private double _lastSampleEditorTime;

        private float _simLatencyMs;
        private float _simJitterMs;
        private float _simLossPct;
        private Vector2 _scroll;

        [MenuItem("Window/ChronosEngine/Network Debugger")]
        public static void OpenWindow()
        {
            var wnd = GetWindow<ChronosNetworkDebuggerWindow>("Chronos Debugger");
            wnd.minSize = new Vector2(380f, 500f);
            wnd.Show();
        }

        private void OnEnable()
        {
            EditorApplication.update += OnEditorTick;
        }

        private void OnDisable()
        {
            EditorApplication.update -= OnEditorTick;
        }

        private static ChronosNetworkManager FindManager()
        {
#if UNITY_2022_2_OR_NEWER
            return Object.FindFirstObjectByType<ChronosNetworkManager>();
#else
            return Object.FindObjectOfType<ChronosNetworkManager>();
#endif
        }

        private void OnEditorTick()
        {
            if (!EditorApplication.isPlaying) return;
            double now = EditorApplication.timeSinceStartup;
            if (now - _lastSampleEditorTime < 0.1) return;
            _lastSampleEditorTime = now;

            var mgr = FindManager();
            if (mgr != null && mgr.ConnectionState == ChronosConnectionState.Connected)
            {
                float rtt = mgr.LatestMetrics.wire_rtt_ms > 0.01f ? mgr.LatestMetrics.wire_rtt_ms : mgr.LatestMetrics.rtt_ms;
                _rttHistory[_historyHead] = rtt;
                _historyHead = (_historyHead + 1) % kHistoryLen;
            }
            Repaint();
        }

        private void OnGUI()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            DrawHeaderBanner();
            EditorGUILayout.Space(6f);

            var mgr = FindManager();
            if (!EditorApplication.isPlaying || mgr == null)
            {
                EditorGUILayout.HelpBox(
                    EditorApplication.isPlaying
                        ? "Nessun ChronosNetworkManager attivo nella scena corrente."
                        : "Avvia Play Mode per ispezionare telemetria live, snapshot CHRP e WAN Chaos Conditioner.",
                    MessageType.Info);

                EditorGUILayout.Space(6f);
                if (GUILayout.Button("Toggle 3D BVH Collision Gizmos in SceneView", GUILayout.Height(28f)))
                {
                    ChronosBvhGizmoDrawer.ToggleGizmos();
                }
                EditorGUILayout.EndScrollView();
                return;
            }

            var m = mgr.LatestMetrics;
            DrawSessionSection(mgr, m);
            EditorGUILayout.Space(6f);
            DrawTelemetrySection(mgr, m);
            EditorGUILayout.Space(6f);
            DrawRttSparkline();
            EditorGUILayout.Space(6f);
            DrawWanConditionerSection(mgr);

            EditorGUILayout.EndScrollView();
        }

        private static void DrawHeaderBanner()
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.Label("ChronosEngine Enterprise Network Debugger", EditorStyles.boldLabel);
            GUILayout.Label($"ABI 0x{ChronosNative.ABI_VERSION:X8} | ChaCha20-Poly1305 AEAD | Unbounded Sectors", EditorStyles.miniLabel);
            EditorGUILayout.EndVertical();
        }

        private static void DrawSessionSection(ChronosNetworkManager mgr, ChronosClientMetrics m)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.Label("Session & Security", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("State", mgr.ConnectionState.ToString());
            EditorGUILayout.LabelField("Endpoint", $"{mgr.ActiveHost}:{mgr.ActivePort}");
            EditorGUILayout.LabelField("Session / Local Entity", $"#{m.session_id} / Entity #{mgr.LocalEntityId}");
            EditorGUILayout.LabelField("AEAD Cipher", m.aead_encrypted != 0 ? "ACTIVE (RFC 8439)" : "HANDSHAKE");
            EditorGUILayout.LabelField("Server Shard", $"{m.sv_tickrate_hz} Hz | Sessions: {m.sv_active_sessions} | Entities: {m.sv_total_entities}");
            EditorGUILayout.EndVertical();
        }

        private static void DrawTelemetrySection(ChronosNetworkManager mgr, ChronosClientMetrics m)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.Label("Latency, Bandwidth & Server Tick Budget", EditorStyles.boldLabel);

            float wireRtt = m.wire_rtt_ms > 0.01f ? m.wire_rtt_ms : m.rtt_ms;
            EditorGUILayout.LabelField("Wire RTT / Jitter", $"{wireRtt:F2} ms / {m.jitter_ms:F2} ms");
            EditorGUILayout.LabelField("Action Confirm (P50 / P99)", $"{mgr.ActionRttP50Ms:F1} ms / {mgr.ActionRttP99Ms:F1} ms");
            EditorGUILayout.LabelField("Interp Delay", $"{m.effective_interp_ms:F1} ms");
            EditorGUILayout.LabelField("Throughput (RX / TX)", $"{m.rx_kbps:F1} kbps / {m.tx_kbps:F1} kbps");
            EditorGUILayout.LabelField("Reconciliations", $"{m.recons_count} (max err {m.max_recon_error_px:F2} u)");

            float budget = Mathf.Max(0.1f, m.sv_tick_budget_ms);
            float ratio = Mathf.Clamp01(m.sv_tick_p99_ms / budget);
            Rect r = GUILayoutUtility.GetRect(18f, 20f, "TextField");
            EditorGUI.ProgressBar(r, ratio, $"Server Tick P99: {m.sv_tick_p99_ms:F2} / {budget:F2} ms (Overruns: {m.sv_overruns})");

            EditorGUILayout.EndVertical();
        }

        private void DrawRttSparkline()
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.Label("Live Wire RTT History (0 - 150 ms)", EditorStyles.boldLabel);
            Rect graphRect = GUILayoutUtility.GetRect(100f, 64f);
            EditorGUI.DrawRect(graphRect, new Color(0.11f, 0.13f, 0.16f, 1f));

            Handles.BeginGUI();
            Handles.color = new Color(0.2f, 0.85f, 0.55f, 0.95f);
            Vector3 prev = Vector3.zero;
            for (int i = 0; i < kHistoryLen; i++)
            {
                int idx = (_historyHead + i) % kHistoryLen;
                float val = Mathf.Clamp(_rttHistory[idx], 0f, 150f);
                float x = Mathf.Lerp(graphRect.xMin + 2f, graphRect.xMax - 2f, i / (float)(kHistoryLen - 1));
                float y = Mathf.Lerp(graphRect.yMax - 3f, graphRect.yMin + 3f, val / 150f);
                Vector3 pt = new Vector3(x, y, 0f);
                if (i > 0) Handles.DrawLine(prev, pt);
                prev = pt;
            }
            Handles.EndGUI();
            EditorGUILayout.EndVertical();
        }

        private void DrawWanConditionerSection(ChronosNetworkManager mgr)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.Label("Live WAN Chaos Conditioner (Client Native)", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            _simLatencyMs = EditorGUILayout.Slider("Simulated Latency (ms)", _simLatencyMs, 0f, 300f);
            _simJitterMs  = EditorGUILayout.Slider("Simulated Jitter (ms)", _simJitterMs, 0f, 80f);
            _simLossPct   = EditorGUILayout.Slider("Packet Loss (%)", _simLossPct, 0f, 25f);
            if (EditorGUI.EndChangeCheck())
            {
                mgr.SetNetworkConditioner(_simLatencyMs, _simJitterMs, _simLossPct);
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("LAN (0ms)")) ApplyPreset(mgr, 0f, 0f, 0f);
            if (GUILayout.Button("EU Fiber (25ms)")) ApplyPreset(mgr, 25f, 2f, 0f);
            if (GUILayout.Button("4G LTE (65ms)")) ApplyPreset(mgr, 65f, 14f, 1.5f);
            if (GUILayout.Button("Chaos (140ms/5%)")) ApplyPreset(mgr, 140f, 30f, 5.0f);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(4f);
            if (GUILayout.Button(ChronosBvhGizmoDrawer.Enabled ? "Hide BVH Collision Gizmos" : "Show BVH Collision Gizmos"))
            {
                ChronosBvhGizmoDrawer.ToggleGizmos();
            }
            EditorGUILayout.EndVertical();
        }

        private void ApplyPreset(ChronosNetworkManager mgr, float lat, float jit, float loss)
        {
            _simLatencyMs = lat;
            _simJitterMs  = jit;
            _simLossPct   = loss;
            mgr.SetNetworkConditioner(lat, jit, loss);
        }
    }
}
