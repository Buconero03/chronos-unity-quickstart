using System.Collections.Generic;
using ChronosEngine.Unity;
using UnityEngine;

namespace ChronosQuickstart
{
    /// <summary>
    /// 5-Minute ChronosEngine Quickstart:
    /// Spawns a local blue capsule (WASD movement) and syncs remote orange capsules
    /// over authoritative AEAD ChaCha20-Poly1305 UDP via UPM com.chronosengine.sdk v1.0.0.
    /// </summary>
    public class ChronosQuickstartController : MonoBehaviour
    {
        public ChronosNetworkManager networkManager;
        public string serverHost = "127.0.0.1";
        public ushort serverPort = 7777;
        public string authSecret = "quickstart-dev-secret";
        public float moveSpeed = 6.5f;

        private Transform _localCapsule;
        private readonly Dictionary<ushort, Transform> _remoteCapsules = new Dictionary<ushort, Transform>();
        private readonly HashSet<ushort> _seen = new HashSet<ushort>();
        private readonly List<ushort> _toRemove = new List<ushort>();
        private float _yawDeg;

        private void Start()
        {
            if (networkManager == null) networkManager = FindFirstObjectByType<ChronosNetworkManager>();
            _localCapsule = CreateCapsule("LocalCapsule_P1", new Color(0.20f, 0.85f, 1.0f));
            _localCapsule.position = new Vector3(0f, 1f, 0f);
        }

        private void Update()
        {
            float mx = Input.GetAxisRaw("Horizontal");
            float my = Input.GetAxisRaw("Vertical");
            if (Input.GetKey(KeyCode.Q)) _yawDeg -= 120f * Time.deltaTime;
            if (Input.GetKey(KeyCode.E)) _yawDeg += 120f * Time.deltaTime;

            Vector3 dir = (Quaternion.Euler(0f, _yawDeg, 0f) * new Vector3(mx, 0f, my)).normalized;
            if (_localCapsule != null)
            {
                _localCapsule.position += dir * (moveSpeed * Time.deltaTime);
                _localCapsule.rotation = Quaternion.Euler(0f, _yawDeg, 0f);
            }

            if (networkManager == null) return;
            networkManager.InputMoveX = mx;
            networkManager.InputMoveY = my;
            networkManager.InputAimYawRad = (90f - _yawDeg) * Mathf.Deg2Rad;
            networkManager.InputButtons = Input.GetKeyDown(KeyCode.Space) ? (byte)0x02 : (byte)0x00;

            if (networkManager.ConnectionState != ChronosConnectionState.Connected) return;

            ushort localId = networkManager.LocalEntityId;
            var ents = networkManager.SampledEntities;
            int cnt = networkManager.SampledEntityCount;
            _seen.Clear();

            for (int i = 0; i < cnt; i++)
            {
                var e = ents[i];
                if (e.active == 0 || e.id == 0) continue;
                Vector3 pos = networkManager.ChronosToUnityPos(e.x, e.y, e.z);
                if (e.id == localId)
                {
                    if (_localCapsule != null)
                        _localCapsule.position = Vector3.Lerp(_localCapsule.position, pos + Vector3.up, Time.deltaTime * 12f);
                    continue;
                }
                _seen.Add(e.id);
                if (!_remoteCapsules.TryGetValue(e.id, out Transform remote))
                {
                    remote = CreateCapsule($"RemoteCapsule_{e.id}", new Color(1.0f, 0.52f, 0.18f));
                    _remoteCapsules[e.id] = remote;
                }
                remote.position = Vector3.Lerp(remote.position, pos + Vector3.up, Time.deltaTime * 14f);
            }

            _toRemove.Clear();
            foreach (var kv in _remoteCapsules) if (!_seen.Contains(kv.Key)) _toRemove.Add(kv.Key);
            for (int i = 0; i < _toRemove.Count; i++)
            {
                if (_remoteCapsules[_toRemove[i]] != null) Destroy(_remoteCapsules[_toRemove[i]].gameObject);
                _remoteCapsules.Remove(_toRemove[i]);
            }
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(14, 14, 320, 155), GUI.skin.box);
            GUILayout.Label("<b>ChronosEngine 5-Min Quickstart (AEAD UDP)</b>");
            serverHost = GUILayout.TextField(serverHost);
            string portStr = GUILayout.TextField(serverPort.ToString());
            if (ushort.TryParse(portStr, out ushort parsedPort)) serverPort = parsedPort;
            authSecret = GUILayout.PasswordField(authSecret, '*');
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Connect AEAD")) networkManager?.ConnectTo(serverHost, serverPort, authSecret);
            if (GUILayout.Button("Disconnect")) networkManager?.DisconnectClient();
            GUILayout.EndHorizontal();
            string st = networkManager != null ? networkManager.ConnectionState.ToString() : "NoManager";
            GUILayout.Label($"State: {st} | Remotes: {_remoteCapsules.Count} | WASD + Q/E");
            GUILayout.EndArea();
        }

        private static Transform CreateCapsule(string name, Color color)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = name;
            var r = go.GetComponent<Renderer>();
            if (r != null) r.material.color = color;
            return go.transform;
        }
    }
}
