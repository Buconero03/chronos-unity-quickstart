using System;
using System.Collections.Generic;
using UnityEngine;

namespace ChronosEngine.Unity
{
    public enum ChronosTransformAuthority
    {
        /// <summary>
        /// Segue direttamente un'entita autoritativa del server C++20 (CHRP snapshot + settori illimitati).
        /// </summary>
        ServerEntitySnapshot = 0,

        /// <summary>
        /// Sincronizza un GameObject arbitrario (porte, veicoli, oggetti custom) dal client proprietario
        /// verso tutti gli altri client tramite canale binario zero-alloc (channel 14).
        /// </summary>
        ClientOwnerChannel = 1
    }

    /// <summary>
    /// Componente Zero-Code Drag-and-Drop per sincronizzare posizione, rotazione e velocita
    /// senza scrivere codice di serializzazione o networking manuale. Zero GC alloc per frame.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("ChronosEngine/Chronos Transform")]
    public class ChronosTransform : MonoBehaviour
    {
        public const ushort kTransformSyncChannel = 14;
        private const byte kWireMagic = 0xC7;
        private const int kPacketSize = 27;

        [Header("Authority & Identity")]
        public ChronosTransformAuthority authority = ChronosTransformAuthority.ServerEntitySnapshot;

        [Tooltip("Usato in modalita ServerEntitySnapshot. 0 = segue automaticamente LocalEntityId.")]
        public ushort serverEntityId = 0;

        [Tooltip("ID univoco dell'oggetto di scena per ClientOwnerChannel.")]
        public uint networkObjectId = 1001;

        [Tooltip("Se true in modalita ClientOwnerChannel, questa istanza trasmette la propria Transform.")]
        public bool isLocalOwner = false;

        [Header("Synchronization Axes")]
        public bool syncPosition = true;
        public bool syncRotation = true;
        public bool extrapolateVelocity = true;

        [Header("Bandwidth & Smoothing")]
        [Range(5f, 60f)]
        public float sendRateHz = 20f;
        public float positionThreshold = 0.005f;
        public float rotationThresholdDeg = 0.35f;
        [Range(4f, 40f)]
        public float remoteLerpSpeed = 18f;

        private static readonly Dictionary<uint, ChronosTransform> s_clientObjects = new Dictionary<uint, ChronosTransform>(128);
        private static ChronosNetworkManager s_subscribedManager;
        private static readonly byte[] s_txScratch = new byte[32];

        private ChronosNetworkManager _manager;
        private Vector3 _targetPosition;
        private Vector3 _targetVelocity;
        private Quaternion _targetRotation = Quaternion.identity;
        private bool _hasRemoteTarget;
        private float _lastSentTime;
        private Vector3 _lastSentPos;
        private Quaternion _lastSentRot = Quaternion.identity;

        private static ChronosNetworkManager LocateManager()
        {
#if UNITY_2022_2_OR_NEWER
            return UnityEngine.Object.FindFirstObjectByType<ChronosNetworkManager>();
#else
            return UnityEngine.Object.FindObjectOfType<ChronosNetworkManager>();
#endif
        }

        private void OnEnable()
        {
            _manager = LocateManager();
            _targetPosition = transform.position;
            _targetRotation = transform.rotation;
            _hasRemoteTarget = false;

            if (authority == ChronosTransformAuthority.ClientOwnerChannel && networkObjectId != 0)
            {
                s_clientObjects[networkObjectId] = this;
                EnsureRouterBound(_manager);
            }
        }

        private void OnDisable()
        {
            if (networkObjectId != 0 && s_clientObjects.TryGetValue(networkObjectId, out ChronosTransform cur) && cur == this)
            {
                s_clientObjects.Remove(networkObjectId);
            }
        }

        private static void EnsureRouterBound(ChronosNetworkManager mgr)
        {
            if (mgr == null || s_subscribedManager == mgr) return;
            if (s_subscribedManager != null)
            {
                s_subscribedManager.OnCustomReliableMessage -= OnStaticCustomMessage;
            }
            s_subscribedManager = mgr;
            s_subscribedManager.OnCustomReliableMessage += OnStaticCustomMessage;
        }

        private static void OnStaticCustomMessage(ChronosClientCustomMsg msg)
        {
            if (msg.channel_id != kTransformSyncChannel || msg.payload_len < kPacketSize || msg.payload == null) return;
            byte[] buf = msg.payload;
            if (buf[0] != kWireMagic) return;

            uint objId = ReadUInt32LE(buf, 1);
            if (!s_clientObjects.TryGetValue(objId, out ChronosTransform target) || target == null || target.isLocalOwner)
            {
                return;
            }

            float px = ReadFloatLE(buf, 5);
            float py = ReadFloatLE(buf, 9);
            float pz = ReadFloatLE(buf, 13);
            float vx = HalfScaleToFloat(ReadInt16LE(buf, 17), 50.0f);
            float vy = HalfScaleToFloat(ReadInt16LE(buf, 19), 50.0f);
            float vz = HalfScaleToFloat(ReadInt16LE(buf, 21), 50.0f);
            float rx = HalfScaleToFloat(ReadInt16LE(buf, 23), 180.0f);
            float ry = HalfScaleToFloat(ReadInt16LE(buf, 25), 180.0f);

            target._targetPosition = new Vector3(px, py, pz);
            target._targetVelocity = new Vector3(vx, vy, vz);
            target._targetRotation = Quaternion.Euler(rx, ry, 0f);
            target._hasRemoteTarget = true;
        }

        private void LateUpdate()
        {
            if (_manager == null)
            {
                _manager = LocateManager();
                if (_manager == null) return;
                if (authority == ChronosTransformAuthority.ClientOwnerChannel) EnsureRouterBound(_manager);
            }

            if (_manager.ConnectionState != ChronosConnectionState.Connected) return;

            if (authority == ChronosTransformAuthority.ServerEntitySnapshot)
            {
                ApplyServerSnapshot();
            }
            else
            {
                if (isLocalOwner)
                {
                    BroadcastOwnerTransformIfNeeded();
                }
                else if (_hasRemoteTarget)
                {
                    ApplyInterpolatedClientTarget();
                }
            }
        }

        private void ApplyServerSnapshot()
        {
            ushort wantedId = serverEntityId != 0 ? serverEntityId : _manager.LocalEntityId;
            if (wantedId == 0) return;

            var entities = _manager.SampledEntities;
            int count = _manager.SampledEntityCount;
            for (int i = 0; i < count; i++)
            {
                if (entities[i].id != wantedId || entities[i].active == 0) continue;

                if (syncPosition)
                {
                    transform.position = _manager.ChronosToUnityPos(entities[i].x, entities[i].y, entities[i].z);
                }
                if (syncRotation)
                {
                    float unityYawDeg = 90.0f - entities[i].yaw * Mathf.Rad2Deg;
                    transform.rotation = Quaternion.Euler(0f, unityYawDeg, 0f);
                }
                break;
            }
        }

        private void BroadcastOwnerTransformIfNeeded()
        {
            float now = Time.unscaledTime;
            float interval = 1.0f / Mathf.Max(1.0f, sendRateHz);
            if (now - _lastSentTime < interval) return;

            Vector3 pos = transform.position;
            Quaternion rot = transform.rotation;
            float posDeltaSq = (pos - _lastSentPos).sqrMagnitude;
            float rotDelta = Quaternion.Angle(rot, _lastSentRot);

            if (posDeltaSq < positionThreshold * positionThreshold && rotDelta < rotationThresholdDeg)
            {
                return;
            }

            float dt = Mathf.Max(0.001f, now - _lastSentTime);
            Vector3 vel = _lastSentTime > 0f ? (pos - _lastSentPos) / dt : Vector3.zero;
            Vector3 euler = rot.eulerAngles;
            float pitch = euler.x > 180f ? euler.x - 360f : euler.x;
            float yaw = euler.y > 180f ? euler.y - 360f : euler.y;

            s_txScratch[0] = kWireMagic;
            WriteUInt32LE(s_txScratch, 1, networkObjectId);
            WriteFloatLE(s_txScratch, 5, pos.x);
            WriteFloatLE(s_txScratch, 9, pos.y);
            WriteFloatLE(s_txScratch, 13, pos.z);
            WriteInt16LE(s_txScratch, 17, FloatToHalfScale(vel.x, 50.0f));
            WriteInt16LE(s_txScratch, 19, FloatToHalfScale(vel.y, 50.0f));
            WriteInt16LE(s_txScratch, 21, FloatToHalfScale(vel.z, 50.0f));
            WriteInt16LE(s_txScratch, 23, FloatToHalfScale(pitch, 180.0f));
            WriteInt16LE(s_txScratch, 25, FloatToHalfScale(yaw, 180.0f));

            if (_manager.SendCustomReliable(kTransformSyncChannel, 0, s_txScratch, kPacketSize))
            {
                _lastSentTime = now;
                _lastSentPos = pos;
                _lastSentRot = rot;
            }
        }

        private void ApplyInterpolatedClientTarget()
        {
            float dt = Time.deltaTime;
            if (extrapolateVelocity)
            {
                _targetPosition += _targetVelocity * dt;
            }
            float alpha = 1.0f - Mathf.Exp(-remoteLerpSpeed * dt);
            if (syncPosition)
            {
                transform.position = Vector3.Lerp(transform.position, _targetPosition, alpha);
            }
            if (syncRotation)
            {
                transform.rotation = Quaternion.Slerp(transform.rotation, _targetRotation, alpha);
            }
        }

        private static short FloatToHalfScale(float value, float maxAbs)
        {
            float n = Mathf.Clamp(value / maxAbs, -1f, 1f);
            return (short)Mathf.RoundToInt(n * 32767f);
        }

        private static float HalfScaleToFloat(short q, float maxAbs)
        {
            return (q / 32767f) * maxAbs;
        }

        private static void WriteUInt32LE(byte[] b, int o, uint v)
        {
            b[o]     = (byte)(v & 0xFFu);
            b[o + 1] = (byte)((v >> 8) & 0xFFu);
            b[o + 2] = (byte)((v >> 16) & 0xFFu);
            b[o + 3] = (byte)((v >> 24) & 0xFFu);
        }

        private static uint ReadUInt32LE(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        private static void WriteInt16LE(byte[] b, int o, short v)
        {
            ushort u = (ushort)v;
            b[o]     = (byte)(u & 0xFFu);
            b[o + 1] = (byte)((u >> 8) & 0xFFu);
        }

        private static short ReadInt16LE(byte[] b, int o)
        {
            return (short)(b[o] | (b[o + 1] << 8));
        }

        private static void WriteFloatLE(byte[] b, int o, float v)
        {
            WriteUInt32LE(b, o, (uint)BitConverter.SingleToInt32Bits(v));
        }

        private static float ReadFloatLE(byte[] b, int o)
        {
            return BitConverter.Int32BitsToSingle((int)ReadUInt32LE(b, o));
        }
    }
}
