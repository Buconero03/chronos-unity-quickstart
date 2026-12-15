using System.Collections.Generic;
using ChronosEngine.Unity;
using UnityEngine;

namespace ChronosQuickstart
{
    /// <summary>
    /// Esempio completo non-shooter (VR / Simulazione / Co-op generico) su ChronosEngine UPM SDK:
    /// - Zero armi, zero HP: sincronizza avatar 6-DOF (testa + mani L/R), 2 oggetti condivisi afferrabili
    ///   con trasferimento deterministico di ownership (`[E] Grab/Release`) ed eventi custom (`[G] Ping`).
    /// - Tutta la trasmissione viaggia su UDP cifrato AEAD ChaCha20-Poly1305 (ABI 0x00040300u).
    /// </summary>
    public class ChronosGenericSyncDemo : MonoBehaviour
    {
        [Header("Core References")]
        public ChronosNetworkManager networkManager;
        public ChronosGenericAvatarSync localAvatar;
        public ChronosGenericAvatarSync remoteAvatarTemplate;
        public ChronosGenericObjectSync[] sharedObjects;

        [Header("Connection Settings")]
        public string host = "127.0.0.1";
        public ushort port = 7777;
        public string secret = "quickstart-dev-secret";
        public uint localAvatarId = 1001;
        public uint remoteAvatarId = 1002;

        [Header("Navigation")]
        public float moveSpeed = 5.5f;
        public float turnSpeedDeg = 95f;

        private ChronosGenericObjectSync _grabbedObj;
        private string _lastEventLog = "No generic events yet (press [G] to broadcast).";
        private float _yaw;
        private float _pitch;

        private readonly Dictionary<uint, Material> _objMaterials = new Dictionary<uint, Material>();

        private void OnEnable()
        {
            ChronosGenericEventBus.OnGenericEvent += HandleGenericEvent;
        }

        private void OnDisable()
        {
            ChronosGenericEventBus.OnGenericEvent -= HandleGenericEvent;
        }

        private void Start()
        {
            if (networkManager == null) networkManager = FindFirstObjectByType<ChronosNetworkManager>();
            if (networkManager != null)
            {
                ChronosGenericEventBus.EnsureBound(networkManager);
            }

            if (sharedObjects != null)
            {
                foreach (var obj in sharedObjects)
                {
                    if (obj == null) continue;
                    var rend = obj.GetComponent<Renderer>();
                    if (rend != null)
                    {
                        _objMaterials[obj.objectId] = rend.material;
                    }
                    obj.OnOwnershipChanged += (_, __) => RefreshObjectVisual(obj);
                    obj.OnCustomStateChanged += (_) => RefreshObjectVisual(obj);
                    RefreshObjectVisual(obj);
                }
            }
        }

        private void HandleGenericEvent(ChronosGenericEvent ev)
        {
            _lastEventLog = $"RX Event #{ev.EventId} from sess={ev.SenderSessionId} arg0={ev.Arg0} tag='{ev.Tag}' @ ({ev.Position.x:F1},{ev.Position.z:F1})";
        }

        private void RefreshObjectVisual(ChronosGenericObjectSync obj)
        {
            if (obj == null || !_objMaterials.TryGetValue(obj.objectId, out Material mat) || mat == null) return;
            if (obj.IsGrabbed)
            {
                mat.color = obj.isLocalOwner ? new Color(0.20f, 0.90f, 0.65f) : new Color(0.95f, 0.55f, 0.20f);
            }
            else
            {
                mat.color = (obj.CustomStateCode % 2 == 0) ? new Color(0.25f, 0.72f, 0.98f) : new Color(0.85f, 0.38f, 0.95f);
            }
        }

        private void Update()
        {
            if (localAvatar != null && localAvatar.headOrRoot != null)
            {
                float h = Input.GetAxisRaw("Horizontal");
                float v = Input.GetAxisRaw("Vertical");
                if (Input.GetKey(KeyCode.Q)) _yaw -= turnSpeedDeg * Time.deltaTime;
                if (Input.GetKey(KeyCode.E) && _grabbedObj == null) { /* E handled below for grab */ }
                if (Input.GetKey(KeyCode.LeftArrow)) _yaw -= turnSpeedDeg * Time.deltaTime;
                if (Input.GetKey(KeyCode.RightArrow)) _yaw += turnSpeedDeg * Time.deltaTime;
                if (Input.GetKey(KeyCode.UpArrow)) _pitch = Mathf.Clamp(_pitch - 60f * Time.deltaTime, -45f, 45f);
                if (Input.GetKey(KeyCode.DownArrow)) _pitch = Mathf.Clamp(_pitch + 60f * Time.deltaTime, -45f, 45f);

                Transform root = localAvatar.headOrRoot;
                root.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
                Vector3 fwd = new Vector3(Mathf.Sin(_yaw * Mathf.Deg2Rad), 0f, Mathf.Cos(_yaw * Mathf.Deg2Rad));
                Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
                root.position += (fwd * v + right * h) * (moveSpeed * Time.deltaTime);

                // Animate mock VR hands subtly around local avatar so 6-DOF hand tracking is clearly visible
                float wave = Mathf.Sin(Time.time * 2.4f) * 0.06f;
                if (localAvatar.leftHand != null)
                {
                    localAvatar.leftHand.position = root.TransformPoint(new Vector3(-0.38f, -0.25f + wave, 0.55f));
                    localAvatar.leftHand.rotation = root.rotation;
                }
                if (localAvatar.rightHand != null)
                {
                    localAvatar.rightHand.position = root.TransformPoint(new Vector3(0.38f, -0.25f - wave, 0.55f));
                    localAvatar.rightHand.rotation = root.rotation;
                }

                if (_grabbedObj != null && localAvatar.rightHand != null)
                {
                    _grabbedObj.transform.position = localAvatar.rightHand.position + root.forward * 0.45f;
                    _grabbedObj.transform.rotation = localAvatar.rightHand.rotation;
                }
            }

            // [E] Grab or Release nearest shared object
            if (Input.GetKeyDown(KeyCode.E))
            {
                if (_grabbedObj != null)
                {
                    _grabbedObj.Release();
                    _grabbedObj = null;
                }
                else
                {
                    TryGrabNearestObject();
                }
            }

            // [T] Toggle custom simulation state code on nearest shared object
            if (Input.GetKeyDown(KeyCode.T))
            {
                var nearest = FindNearestSharedObject(6.0f);
                if (nearest != null)
                {
                    nearest.SetCustomState(nearest.CustomStateCode + 1);
                }
            }

            // [G] Broadcast generic simulation/VR event over Channel 18
            if (Input.GetKeyDown(KeyCode.G) && networkManager != null && localAvatar != null)
            {
                bool sent = ChronosGenericEventBus.SendEvent(
                    networkManager,
                    eventId: 101,
                    arg0: Time.frameCount,
                    arg1: Time.time,
                    position: localAvatar.headOrRoot.position,
                    tag: "sim_ping"
                );
                if (sent)
                {
                    _lastEventLog = $"TX Event #101 'sim_ping' @ ({localAvatar.headOrRoot.position.x:F1},{localAvatar.headOrRoot.position.z:F1})";
                }
            }
        }

        private ChronosGenericObjectSync FindNearestSharedObject(float maxDist)
        {
            if (sharedObjects == null || localAvatar == null || localAvatar.headOrRoot == null) return null;
            ChronosGenericObjectSync best = null;
            float bestSq = maxDist * maxDist;
            Vector3 p = localAvatar.headOrRoot.position;
            foreach (var obj in sharedObjects)
            {
                if (obj == null) continue;
                float dSq = (obj.transform.position - p).sqrMagnitude;
                if (dSq < bestSq)
                {
                    bestSq = dSq;
                    best = obj;
                }
            }
            return best;
        }

        private void TryGrabNearestObject()
        {
            var nearest = FindNearestSharedObject(4.5f);
            if (nearest != null)
            {
                nearest.Grab();
                _grabbedObj = nearest;
            }
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(14, 14, 390, 290), GUI.skin.box);
            GUILayout.Label("<b>ChronosEngine — Generic Multi-User Sync (VR / Simulation)</b>");
            GUILayout.Label("Zero weapons / zero HP • 6-DOF Avatar + Shared Objects + Custom Events");

            GUILayout.BeginHorizontal();
            GUILayout.Label("Host:", GUILayout.Width(42));
            host = GUILayout.TextField(host, GUILayout.Width(140));
            GUILayout.Label("Port:", GUILayout.Width(36));
            if (ushort.TryParse(GUILayout.TextField(port.ToString(), GUILayout.Width(60)), out ushort p)) port = p;
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Secret:", GUILayout.Width(48));
            secret = GUILayout.PasswordField(secret, '*', GUILayout.Width(190));
            if (GUILayout.Button("Connect AEAD"))
            {
                if (networkManager != null)
                {
                    if (localAvatar != null) localAvatar.avatarId = localAvatarId;
                    if (remoteAvatarTemplate != null) remoteAvatarTemplate.avatarId = remoteAvatarId;
                    networkManager.ConnectTo(host, port, secret);
                }
            }
            GUILayout.EndHorizontal();

            if (networkManager != null)
            {
                var m = networkManager.LatestMetrics;
                GUILayout.Label($"State: <b>{networkManager.ConnectionState}</b> | AEAD: <b>{(m.aead_encrypted != 0 ? "ChaCha20 ON" : "OFF")}</b> | WireRTT: <b>{m.wire_rtt_ms:F1} ms</b>");
            }

            if (sharedObjects != null)
            {
                foreach (var obj in sharedObjects)
                {
                    if (obj == null) continue;
                    string own = obj.IsGrabbed ? (obj.isLocalOwner ? "GRABBED (LOCAL)" : $"GRABBED (SESS {obj.HolderEntityId})") : "FREE";
                    GUILayout.Label($"• {obj.name} [#{obj.objectId}]: {own} | state={obj.CustomStateCode} | epoch={obj.OwnershipEpoch}");
                }
            }

            GUILayout.Label($"Event Bus: {_lastEventLog}");
            GUILayout.Label("<color=#94a3b8>[WASD]+Arrows Move/Look | [E] Grab/Release | [T] State | [G] Event | [F5] Netgraph</color>");
            GUILayout.EndArea();
        }
    }
}
