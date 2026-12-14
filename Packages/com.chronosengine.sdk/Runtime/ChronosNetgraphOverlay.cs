using System.Collections.Generic;
using UnityEngine;

namespace ChronosEngine.Unity
{
    /// <summary>
    /// Fase 48C/50: Overlay Netgraph (F5) + Mirino Tattico Centrale, Indicatore Arma Attiva e Hitmarker Flash.
    /// - Calcola `ovrDelta10s` su finestra mobile di 10 s (zero falsi `C DEGRADED`)
    /// - Zero allocazioni Texture2D per frame (singola texture 1x1 cachata)
    /// </summary>
    public class ChronosNetgraphOverlay : MonoBehaviour
    {
        private struct OvrSample
        {
            public double TimeSec;
            public uint OverrunsTotal;
        }

        public ChronosNetworkManager networkManager;
        public MonoBehaviour playerController;
        public bool visible = true;
        [Tooltip("False = 1 riga compatta in alto a sinistra di default; premere F5 per aprire il pannello dettagliato.")]
        public bool detailedView = false;
        public bool drawCrosshairAndWeaponHud = true;

        private readonly Queue<OvrSample> _ovrWindow = new Queue<OvrSample>(64);
        private double _lastSampleTime = -10.0;
        private double _shardSwitchGraceUntil = 0.0;
        private ushort _lastSamplePort = 0;
        private ushort _lastSampleTickrate = 0;

        private Texture2D _whiteTex;
        private float _hitmarkerExpireAt = 0f;
        private bool _hitmarkerCritical = false;

        public int CurrentOvrDelta10s { get; private set; }
        public string CurrentGrade { get; private set; } = "INIT";

        private void Awake()
        {
            _whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _whiteTex.SetPixel(0, 0, Color.white);
            _whiteTex.Apply();
        }

        private void OnEnable()
        {
#if UNITY_2023_1_OR_NEWER
            if (networkManager == null) networkManager = FindFirstObjectByType<ChronosNetworkManager>();
#else
            if (networkManager == null) networkManager = FindObjectOfType<ChronosNetworkManager>();
#endif
            if (networkManager != null)
            {
                networkManager.OnCombatEvent += HandleCombatEvent;
                networkManager.OnShardChanged += HandleShardChanged;
            }
        }

        private void OnDisable()
        {
            if (networkManager != null)
            {
                networkManager.OnCombatEvent -= HandleCombatEvent;
                networkManager.OnShardChanged -= HandleShardChanged;
            }
        }

        private void HandleShardChanged(ushort newPort, string mapPath)
        {
            _lastSamplePort = newPort;
            _lastSampleTickrate = 0;
            _ovrWindow.Clear();
            CurrentOvrDelta10s = 0;
            _lastSampleTime = -10.0;
            _shardSwitchGraceUntil = Time.realtimeSinceStartupAsDouble + 1.0;
        }

        private void HandleCombatEvent(ChronosClientCombatEvent ce)
        {
            if (networkManager == null) return;
            if (ce.shooter_id == networkManager.LocalEntityId && ce.damage > 0)
            {
                _hitmarkerExpireAt = Time.time + 0.18f;
                _hitmarkerCritical = (ce.hit_zone == 2 || ce.damage >= 50);
            }
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F5))
            {
                if (!visible)
                {
                    visible = true;
                    detailedView = true;
                }
                else
                {
                    detailedView = !detailedView;
                }
            }

            if (networkManager == null) return;

            var m = networkManager.LatestMetrics;
            double now = Time.realtimeSinceStartupAsDouble;

            if (networkManager.ActivePort != _lastSamplePort || (m.sv_tickrate_hz > 0 && _lastSampleTickrate > 0 && m.sv_tickrate_hz != _lastSampleTickrate))
            {
                _lastSamplePort = networkManager.ActivePort;
                _lastSampleTickrate = m.sv_tickrate_hz;
                _ovrWindow.Clear();
                CurrentOvrDelta10s = 0;
                _lastSampleTime = -10.0;
                _shardSwitchGraceUntil = now + 1.0;
            }
            else if (_lastSampleTickrate == 0 && m.sv_tickrate_hz > 0)
            {
                _lastSampleTickrate = m.sv_tickrate_hz;
            }

            if (networkManager.ConnectionState == ChronosConnectionState.Connected && now >= _shardSwitchGraceUntil && (now - _lastSampleTime) >= 0.25)
            {
                _lastSampleTime = now;
                if (_ovrWindow.Count > 0 && m.sv_overruns < _ovrWindow.Peek().OverrunsTotal)
                {
                    _ovrWindow.Clear();
                }
                _ovrWindow.Enqueue(new OvrSample { TimeSec = now, OverrunsTotal = m.sv_overruns });
                while (_ovrWindow.Count > 1 && (now - _ovrWindow.Peek().TimeSec) > 10.0)
                {
                    _ovrWindow.Dequeue();
                }
                uint oldest = _ovrWindow.Count > 0 ? _ovrWindow.Peek().OverrunsTotal : m.sv_overruns;
                CurrentOvrDelta10s = m.sv_overruns >= oldest ? (int)(m.sv_overruns - oldest) : 0;
            }
            else if (networkManager.ConnectionState != ChronosConnectionState.Connected)
            {
                _ovrWindow.Clear();
                CurrentOvrDelta10s = 0;
            }

            CurrentGrade = ComputeLiveGrade(networkManager.ConnectionState, m, CurrentOvrDelta10s, networkManager.DisconnectCount);
        }

        private static string ComputeLiveGrade(ChronosConnectionState state, ChronosClientMetrics m, int ovrDelta10s, int disconnects)
        {
            if (state != ChronosConnectionState.Connected)
            {
                return state.ToString().ToUpperInvariant();
            }

            float budget = m.sv_tick_budget_ms > 0.1f ? m.sv_tick_budget_ms : ((m.sv_tickrate_hz >= 100) ? 7.81f : 16.67f);
            float wireRtt = m.wire_rtt_ms > 0.01f ? m.wire_rtt_ms : m.rtt_ms;

            // Fase 54: evita falsi C DEGRADED su spike transitori se SV P99 < 50% budget, ReconErr < 1.0 px e disconnects == 0
            bool healthyCore = (m.sv_tick_p99_ms < budget * 0.50f) && (m.last_recon_error_px < 1.0f) && (disconnects == 0);

            if (m.sv_tick_p99_ms >= budget * 0.90f || (ovrDelta10s >= 3 && !healthyCore) || wireRtt > 180f)
            {
                return "C DEGRADED";
            }
            if (m.sv_tick_p99_ms >= budget * 0.70f || (ovrDelta10s > 0 && !healthyCore) || ovrDelta10s >= 3 || wireRtt > 90f || m.jitter_ms > 20f || m.last_recon_error_px > 4.0f)
            {
                return "B WARN";
            }
            if (m.sv_tick_p99_ms < budget * 0.60f && ovrDelta10s == 0 && wireRtt <= 50f && m.jitter_ms <= 10f && m.last_recon_error_px < 2.0f)
            {
                return "A+ PRO";
            }
            return "A WAN";
        }

        private static string GetGradeColorHex(string grade)
        {
            if (grade == "A+ PRO") return "#35F27A";
            if (grade == "A WAN") return "#38D9FF";
            if (grade == "B WARN") return "#FFD154";
            if (grade == "C DEGRADED") return "#FF5959";
            return "#CBD5E1";
        }

        private void DrawRect(float x, float y, float w, float h, Color col)
        {
            if (_whiteTex == null) return;
            GUI.color = col;
            GUI.DrawTexture(new Rect(x, y, w, h), _whiteTex);
        }

        private void DrawCrosshairAndWeaponHud()
        {
            float cx = Screen.width * 0.5f;
            float cy = Screen.height * 0.5f;
            bool firing = networkManager != null && (networkManager.InputButtons & 0x01) != 0;
            float gap = firing ? 8.5f : 5.5f;
            float len = 8.0f;
            float thick = 2.0f;

            // Crosshair tattico ciano pulito con leggera ombra scura
            Color shadow = new Color(0f, 0f, 0f, 0.55f);
            Color accent = new Color(0.45f, 0.96f, 1.0f, 0.92f);
            DrawRect(cx - gap - len - 1f, cy - 1.5f, len + 2f, thick + 1f, shadow);
            DrawRect(cx + gap - 1f,       cy - 1.5f, len + 2f, thick + 1f, shadow);
            DrawRect(cx - 1.5f, cy - gap - len - 1f, thick + 1f, len + 2f, shadow);
            DrawRect(cx - 1.5f, cy + gap - 1f,       thick + 1f, len + 2f, shadow);

            DrawRect(cx - gap - len, cy - thick * 0.5f, len, thick, accent);
            DrawRect(cx + gap,       cy - thick * 0.5f, len, thick, accent);
            DrawRect(cx - thick * 0.5f, cy - gap - len, thick, len, accent);
            DrawRect(cx - thick * 0.5f, cy + gap,       thick, len, accent);
            DrawRect(cx - 1f, cy - 1f, 2f, 2f, Color.white);

            // Hitmarker flash diagonale sugli impatti
            if (Time.time < _hitmarkerExpireAt)
            {
                Color hmCol = _hitmarkerCritical ? new Color(1.0f, 0.32f, 0.18f, 0.95f) : new Color(1.0f, 1.0f, 1.0f, 0.92f);
                for (int k = 4; k <= 11; k += 2)
                {
                    DrawRect(cx - k - 1f, cy - k - 1f, 3f, 3f, hmCol);
                    DrawRect(cx + k - 1f, cy - k - 1f, 3f, 3f, hmCol);
                    DrawRect(cx - k - 1f, cy + k - 1f, 3f, 3f, hmCol);
                    DrawRect(cx + k - 1f, cy + k - 1f, 3f, 3f, hmCol);
                }
            }

            // Indicatore Arma Attiva in basso a destra (guidato da bit 0x20 su InputButtons)
            int weapon = (networkManager != null && (networkManager.InputButtons & 0x20) != 0) ? 1 : 0;

            float boxW = 228f;
            float boxH = 54f;
            float bx = Screen.width - boxW - 18f;
            float by = Screen.height - boxH - 18f;
            DrawRect(bx, by, boxW, boxH, new Color(0.04f, 0.07f, 0.11f, 0.80f));
            DrawRect(bx, by, 3f, boxH, weapon == 1 ? new Color(1.0f, 0.55f, 0.15f, 0.95f) : new Color(0.28f, 0.90f, 1.0f, 0.95f));
            GUI.color = Color.white;

            string w1 = weapon == 0 ? "<color=#47F2FF><b>[1] PULSE RIFLE</b></color>" : "<color=#7A8B9E>[1] Pulse Rifle</color>";
            string w2 = weapon == 1 ? "<color=#FF9838><b>[2] ROCKET LAUNCHER</b></color>" : "<color=#7A8B9E>[2] Rocket Launcher</color>";
            GUI.Label(new Rect(bx + 12f, by + 6f,  boxW - 16f, 20f), w1);
            GUI.Label(new Rect(bx + 12f, by + 28f, boxW - 16f, 20f), w2);
        }

        private void OnGUI()
        {
            if (networkManager == null) return;

            var rec = ChronosFlightRecorder.Instance;
            long t0 = rec != null ? rec.BeginPhase(ChronosFlightPhase.HudOnGui) : 0;

            try
            {
                Color prevColor = GUI.color;
                if (drawCrosshairAndWeaponHud)
                {
                    DrawCrosshairAndWeaponHud();
                }

                if (visible)
                {
                    var m = networkManager.LatestMetrics;
                    float budget = m.sv_tick_budget_ms > 0.1f ? m.sv_tick_budget_ms : ((m.sv_tickrate_hz >= 100) ? 7.81f : 16.67f);
                    string grade = CurrentGrade;
                    string gradeHex = GetGradeColorHex(grade);
                    string aeadTag = m.aead_encrypted != 0 ? "AEAD" : "PLAIN";
                    float rttDisp = m.wire_rtt_ms > 0.01f ? m.wire_rtt_ms : m.rtt_ms;

                    if (!detailedView)
                    {
                        // Modalità compatta 1-riga di default (pulisce la visuale; F5 apre i dettagli completi)
                        DrawRect(14, 14, 420, 26, new Color(0.05f, 0.08f, 0.12f, 0.74f));
                        GUI.color = Color.white;
                        string stColor = networkManager.ConnectionState == ChronosConnectionState.Connected ? "#35F27A" : "#FFD154";
                        GUI.Label(new Rect(22, 17, 408, 20),
                            $"<color={stColor}><b>{networkManager.ConnectionState}</b></color> | {m.sv_tickrate_hz} Hz | RTT {rttDisp:F0} ms | {aeadTag} | <color=#94A3B8>[F5] Details</color>");
                    }
                    else
                    {
                        DrawRect(14, 14, 590, 136, new Color(0.05f, 0.08f, 0.12f, 0.84f));
                        GUI.color = Color.white;

                        GUI.Label(new Rect(24, 20, 570, 20),
                            $"<b>ChronosEngine Unity URP SDK v4.3.0 [F5]</b>  |  {networkManager.ConnectionState}  |  <color={gradeHex}><b>{grade}</b></color>");
                        GUI.Label(new Rect(24, 40, 570, 20),
                            $"SHARD :{networkManager.ActivePort} ({m.sv_tickrate_hz} Hz)  |  SV P99: {m.sv_tick_p99_ms:F2}/{budget:F2} ms  |  OVR: {m.sv_overruns} (+{CurrentOvrDelta10s}/10s)  |  OPS: {m.sv_total_entities}");
                        GUI.Label(new Rect(24, 60, 570, 20),
                            $"NET: Wire RTT {m.wire_rtt_ms:F1} ms (+/-{m.jitter_ms:F1} ms)  |  INT: {m.effective_interp_ms:F0} ms  |  ReconErr: {m.last_recon_error_px:F2} px");
                        GUI.Label(new Rect(24, 80, 570, 20),
                            $"ACT RTT: P50 {networkManager.ActionRttP50Ms:F1} ms | P99 {networkManager.ActionRttP99Ms:F1} ms  |  BW: IN {m.rx_kbps:F1} KB/s | OUT {m.tx_kbps:F1} KB/s");
                        GUI.Label(new Rect(24, 100, 570, 20),
                            $"AEAD: {(m.aead_encrypted != 0 ? "ChaCha20" : "OFF")}  |  Mask: 0x{networkManager.DestructibleMask:X8}");
                        GUI.Label(new Rect(24, 120, 570, 20),
                            "Controls: WASD Move | Mouse Look | Space Jump | [1-6] Weapons | [R] Reload | ESC Cursor");
                    }
                }
                GUI.color = prevColor;
            }
            finally
            {
                if (rec != null) rec.EndPhase(ChronosFlightPhase.HudOnGui, t0);
            }
        }
    }
}
