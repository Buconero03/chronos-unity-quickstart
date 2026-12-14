using System.Collections.Generic;
using UnityEngine;
using ChronosEngine.Unity;

/// <summary>
/// ChronosEngine Minimal Hello World (~60 lines, zero MegaCity dependencies).
/// Connects via UDP AEAD ChaCha20-Poly1305, sends WASD input, spawns/moves
/// colored capsules for every replicated entity and renders live RTT / ACT RTT / OVR.
/// </summary>
public class ChronosHelloWorld : MonoBehaviour
{
    public string serverHost = "127.0.0.1";
    public ushort serverPort = 7777;
    public string authSecret = "chronos-dev-secret";

    private ChronosNetworkManager _net;
    private readonly Dictionary<ushort, GameObject> _capsules = new Dictionary<ushort, GameObject>(64);
    private Material _localMat;
    private Material _remoteMat;

    private void Awake()
    {
        _net = GetComponent<ChronosNetworkManager>() ?? gameObject.AddComponent<ChronosNetworkManager>();
        _net.serverHost = serverHost;
        _net.serverPort = serverPort;
        _net.authSecret = authSecret;
        _net.mapObjRelativePath = "";

        var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        _localMat  = new Material(shader) { color = new Color(0.18f, 0.88f, 1.0f) };
        _remoteMat = new Material(shader) { color = new Color(1.0f, 0.56f, 0.16f) };
    }

    private void Update()
    {
        if (_net == null) return;
        _net.InputMoveX = Input.GetAxisRaw("Horizontal");
        _net.InputMoveY = Input.GetAxisRaw("Vertical");
        _net.InputButtons = (byte)((Input.GetKey(KeyCode.Space) ? 0x02 : 0x00) | 0x10);

        int count = _net.SampledEntityCount;
        var entities = _net.SampledEntities;
        for (int i = 0; i < count; i++)
        {
            var e = entities[i];
            if (!_capsules.TryGetValue(e.id, out var go))
            {
                go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                go.name = $"ChronosEntity_{e.id}";
                go.GetComponent<Renderer>().sharedMaterial = (e.id == _net.LocalEntityId) ? _localMat : _remoteMat;
                _capsules[e.id] = go;
            }
            go.SetActive(e.active != 0);
            go.transform.position = _net.ChronosToUnityPos(e.x, e.y, e.z);
        }
    }

    private void OnGUI()
    {
        if (_net == null) return;
        var m = _net.LatestMetrics;
        GUI.Box(new Rect(14, 14, 470, 82),
            $"ChronosEngine Hello World  |  {_net.ConnectionState}  |  AEAD: {(m.aead_encrypted != 0 ? "ChaCha20" : "OFF")}\n" +
            $"RTT: {m.wire_rtt_ms:F1} ms  |  ACT RTT: P50 {_net.ActionRttP50Ms:F1} ms / P99 {_net.ActionRttP99Ms:F1} ms\n" +
            $"SHARD :{serverPort} ({m.sv_tickrate_hz} Hz)  |  SV P99: {m.sv_tick_p99_ms:F2} ms  |  OVR: {m.sv_overruns}  |  OPS: {m.sv_total_entities}");
    }
}
