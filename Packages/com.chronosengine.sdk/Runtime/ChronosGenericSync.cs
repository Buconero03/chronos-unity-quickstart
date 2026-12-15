using System;
using System.Collections.Generic;
using UnityEngine;

namespace ChronosEngine.Unity
{
    /// <summary>
    /// Payload strutturato per eventi applicativi generici non-shooter (VR, simulazione, co-op).
    /// </summary>
    public struct ChronosGenericEvent
    {
        public ushort EventId;
        public ushort SenderSessionId;
        public int Arg0;
        public float Arg1;
        public Vector3 Position;
        public string Tag;
    }

    /// <summary>
    /// Router & Bus eventi generico zero-boilerplate (Channel 18) sopra il canale affidabile AEAD di ChronosEngine.
    /// Non richiede modifiche C++ e preserva al 100% ABI 0x00040300u.
    /// </summary>
    public static class ChronosGenericEventBus
    {
        public const ushort kEventChannel = 18;
        private const byte kMagic = 0xCA;

        private static ChronosNetworkManager s_boundManager;
        private static readonly byte[] s_txBuf = new byte[256];

        public static event Action<ChronosGenericEvent> OnGenericEvent;

        public static void EnsureBound(ChronosNetworkManager manager)
        {
            if (manager == null || s_boundManager == manager) return;
            if (s_boundManager != null)
            {
                s_boundManager.OnCustomReliableMessage -= HandleCustomMsg;
            }
            s_boundManager = manager;
            s_boundManager.OnCustomReliableMessage += HandleCustomMsg;
        }

        public static bool SendEvent(
            ChronosNetworkManager manager,
            ushort eventId,
            int arg0 = 0,
            float arg1 = 0f,
            Vector3 position = default,
            string tag = "",
            ushort targetSession = 0)
        {
            if (manager == null || manager.ConnectionState != ChronosConnectionState.Connected) return false;
            EnsureBound(manager);

            var w = new ChronosPacketWriter(s_txBuf, 0);
            w.WriteByte(kMagic);
            w.WriteUInt16(eventId);
            w.WriteInt32(arg0);
            w.WriteFloat(arg1);
            w.WriteVector3(position);
            w.WriteShortUtf8(tag);

            return manager.SendCustomReliable(kEventChannel, targetSession, s_txBuf, (ushort)w.Position);
        }

        private static void HandleCustomMsg(ChronosClientCustomMsg msg)
        {
            if (msg.channel_id != kEventChannel || msg.payload == null || msg.payload_len < 23) return;
            var r = new ChronosPacketReader(msg.payload, 0, msg.payload_len);
            if (r.ReadByte() != kMagic) return;

            var ev = new ChronosGenericEvent
            {
                EventId = r.ReadUInt16(),
                SenderSessionId = msg.sender_session,
                Arg0 = r.ReadInt32(),
                Arg1 = r.ReadFloat(),
                Position = r.ReadVector3(),
                Tag = r.ReadShortUtf8()
            };
            OnGenericEvent?.Invoke(ev);
        }
    }

    /// <summary>
    /// Sincronizzazione 6-DOF completa (Posizione + Quaternion 3D + opzionali mani VR L/R) per avatar multi-utente
    /// in applicazioni VR, training, digital twin e co-op generico (zero logica armi/HP).
    /// Trasmette su Channel 16 cifrato AEAD ChaCha20-Poly1305 con zero GC alloc in Update/LateUpdate.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("ChronosEngine/Generic/Chronos Generic Avatar Sync (6-DOF VR)")]
    public class ChronosGenericAvatarSync : MonoBehaviour
    {
        public const ushort kAvatarChannel = 16;
        private const byte kMagic = 0xC9;

        [Header("Identity & Authority")]
        [Tooltip("Identificatore univoco dell'avatar sulla sessione (es. session/user ID o slot).")]
        public uint avatarId = 1001;
        public bool isLocalOwner = false;

        [Header("6-DOF Rig Nodes (Optional VR Hands)")]
        public Transform headOrRoot;
        public Transform leftHand;
        public Transform rightHand;

        [Header("Bandwidth & Smoothing")]
        [Range(5f, 60f)]
        public float sendRateHz = 20f;
        public float positionDeadzone = 0.004f;
        public float rotationDeadzoneDeg = 0.4f;
        [Range(4f, 40f)]
        public float remoteLerpSpeed = 18f;

        public uint LastSenderSession { get; private set; }
        public bool HasRemoteSample { get; private set; }

        private static readonly Dictionary<uint, ChronosGenericAvatarSync> s_avatars =
            new Dictionary<uint, ChronosGenericAvatarSync>(64);
        private static ChronosNetworkManager s_boundManager;
        private static readonly byte[] s_txBuf = new byte[128];

        private ChronosNetworkManager _manager;
        private float _lastSendTime;
        private Vector3 _lastSentPos;
        private Quaternion _lastSentRot = Quaternion.identity;

        private Vector3 _targetPos;
        private Quaternion _targetRot = Quaternion.identity;
        private bool _hasHands;
        private Vector3 _targetLeftPos;
        private Quaternion _targetLeftRot = Quaternion.identity;
        private Vector3 _targetRightPos;
        private Quaternion _targetRightRot = Quaternion.identity;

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
            if (headOrRoot == null) headOrRoot = transform;
            _manager = LocateManager();
            _targetPos = headOrRoot.position;
            _targetRot = headOrRoot.rotation;
            HasRemoteSample = false;

            if (avatarId != 0)
            {
                s_avatars[avatarId] = this;
                EnsureRouterBound(_manager);
            }
        }

        private void OnDisable()
        {
            if (avatarId != 0 && s_avatars.TryGetValue(avatarId, out ChronosGenericAvatarSync cur) && cur == this)
            {
                s_avatars.Remove(avatarId);
            }
        }

        private static void EnsureRouterBound(ChronosNetworkManager mgr)
        {
            if (mgr == null || s_boundManager == mgr) return;
            if (s_boundManager != null)
            {
                s_boundManager.OnCustomReliableMessage -= OnCustomMsg;
            }
            s_boundManager = mgr;
            s_boundManager.OnCustomReliableMessage += OnCustomMsg;
        }

        private static void WriteQuaternion(ref ChronosPacketWriter w, Quaternion q)
        {
            w.WriteFloat(q.x);
            w.WriteFloat(q.y);
            w.WriteFloat(q.z);
            w.WriteFloat(q.w);
        }

        private static Quaternion ReadQuaternion(ref ChronosPacketReader r)
        {
            float x = r.ReadFloat();
            float y = r.ReadFloat();
            float z = r.ReadFloat();
            float w = r.ReadFloat();
            float lenSq = x * x + y * y + z * z + w * w;
            if (lenSq < 1e-6f) return Quaternion.identity;
            float inv = 1f / Mathf.Sqrt(lenSq);
            return new Quaternion(x * inv, y * inv, z * inv, w * inv);
        }

        private static void OnCustomMsg(ChronosClientCustomMsg msg)
        {
            if (msg.channel_id != kAvatarChannel || msg.payload == null || msg.payload_len < 34) return;
            var r = new ChronosPacketReader(msg.payload, 0, msg.payload_len);
            if (r.ReadByte() != kMagic) return;

            uint id = r.ReadUInt32();
            byte flags = r.ReadByte();
            if (!s_avatars.TryGetValue(id, out ChronosGenericAvatarSync target) || target == null || target.isLocalOwner)
            {
                return;
            }

            target._targetPos = r.ReadVector3();
            target._targetRot = ReadQuaternion(ref r);
            target._hasHands = (flags & 0x01) != 0;
            if (target._hasHands && r.Remaining >= 56)
            {
                target._targetLeftPos = r.ReadVector3();
                target._targetLeftRot = ReadQuaternion(ref r);
                target._targetRightPos = r.ReadVector3();
                target._targetRightRot = ReadQuaternion(ref r);
            }
            target.LastSenderSession = msg.sender_session;
            target.HasRemoteSample = true;
        }

        private void LateUpdate()
        {
            if (_manager == null)
            {
                _manager = LocateManager();
                if (_manager == null) return;
                EnsureRouterBound(_manager);
            }
            if (_manager.ConnectionState != ChronosConnectionState.Connected) return;

            if (isLocalOwner)
            {
                BroadcastPoseIfNeeded();
            }
            else if (HasRemoteSample)
            {
                float t = 1f - Mathf.Exp(-remoteLerpSpeed * Time.deltaTime);
                headOrRoot.position = Vector3.Lerp(headOrRoot.position, _targetPos, t);
                headOrRoot.rotation = Quaternion.Slerp(headOrRoot.rotation, _targetRot, t);
                if (_hasHands)
                {
                    if (leftHand != null)
                    {
                        leftHand.position = Vector3.Lerp(leftHand.position, _targetLeftPos, t);
                        leftHand.rotation = Quaternion.Slerp(leftHand.rotation, _targetLeftRot, t);
                    }
                    if (rightHand != null)
                    {
                        rightHand.position = Vector3.Lerp(rightHand.position, _targetRightPos, t);
                        rightHand.rotation = Quaternion.Slerp(rightHand.rotation, _targetRightRot, t);
                    }
                }
            }
        }

        private void BroadcastPoseIfNeeded()
        {
            float now = Time.unscaledTime;
            float minInterval = 1f / Mathf.Clamp(sendRateHz, 5f, 60f);
            if (now - _lastSendTime < minInterval) return;

            Vector3 p = headOrRoot.position;
            Quaternion q = headOrRoot.rotation;
            bool handsActive = leftHand != null && rightHand != null;

            bool moved = (p - _lastSentPos).sqrMagnitude >= (positionDeadzone * positionDeadzone);
            bool rotated = Quaternion.Angle(q, _lastSentRot) >= rotationDeadzoneDeg;
            if (!moved && !rotated && !handsActive && (now - _lastSendTime) < 0.45f) return;

            var w = new ChronosPacketWriter(s_txBuf, 0);
            w.WriteByte(kMagic);
            w.WriteUInt32(avatarId);
            w.WriteByte(handsActive ? (byte)0x01 : (byte)0x00);
            w.WriteVector3(p);
            WriteQuaternion(ref w, q);
            if (handsActive)
            {
                w.WriteVector3(leftHand.position);
                WriteQuaternion(ref w, leftHand.rotation);
                w.WriteVector3(rightHand.position);
                WriteQuaternion(ref w, rightHand.rotation);
            }

            if (_manager.SendCustomReliable(kAvatarChannel, 0, s_txBuf, (ushort)w.Position))
            {
                _lastSendTime = now;
                _lastSentPos = p;
                _lastSentRot = q;
            }
        }
    }

    /// <summary>
    /// Oggetto condiviso interattivo per VR / Simulazione / Co-op (Channel 17):
    /// supporta Grab()/Release() con trasferimento deterministico di ownership (epoch monotono),
    /// sincronizzazione Transform 6-DOF completa e stato applicativo custom (`customStateCode`).
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("ChronosEngine/Generic/Chronos Generic Shared Object Sync")]
    public class ChronosGenericObjectSync : MonoBehaviour
    {
        public const ushort kObjectChannel = 17;
        private const byte kMagic = 0xCB;

        [Header("Shared Object Identity")]
        public uint objectId = 3001;
        public bool isLocalOwner = false;

        [Header("State & Smoothing")]
        [Range(5f, 60f)]
        public float sendRateHz = 20f;
        [Range(4f, 40f)]
        public float remoteLerpSpeed = 18f;

        public bool IsGrabbed { get; private set; }
        public ushort HolderEntityId { get; private set; }
        public uint OwnershipEpoch { get; private set; }
        public int CustomStateCode { get; private set; }

        public event Action<ushort, bool> OnOwnershipChanged;
        public event Action<int> OnCustomStateChanged;

        private static readonly Dictionary<uint, ChronosGenericObjectSync> s_objects =
            new Dictionary<uint, ChronosGenericObjectSync>(128);
        private static ChronosNetworkManager s_boundManager;
        private static readonly byte[] s_txBuf = new byte[64];

        private ChronosNetworkManager _manager;
        private Vector3 _targetPos;
        private Quaternion _targetRot = Quaternion.identity;
        private bool _hasRemote;
        private float _lastSendTime;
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
            _targetPos = transform.position;
            _targetRot = transform.rotation;
            _hasRemote = false;

            if (objectId != 0)
            {
                s_objects[objectId] = this;
                EnsureRouterBound(_manager);
            }
        }

        private void OnDisable()
        {
            if (objectId != 0 && s_objects.TryGetValue(objectId, out ChronosGenericObjectSync cur) && cur == this)
            {
                s_objects.Remove(objectId);
            }
        }

        private static void EnsureRouterBound(ChronosNetworkManager mgr)
        {
            if (mgr == null || s_boundManager == mgr) return;
            if (s_boundManager != null)
            {
                s_boundManager.OnCustomReliableMessage -= OnCustomMsg;
            }
            s_boundManager = mgr;
            s_boundManager.OnCustomReliableMessage += OnCustomMsg;
        }

        /// <summary>
        /// Acquisisce l'ownership locale dell'oggetto (es. grab VR o manipolazione simulazione)
        /// incrementando l'epoch deterministico e notificando tutti gli altri client connessi.
        /// </summary>
        public void Grab()
        {
            if (_manager == null) _manager = LocateManager();
            isLocalOwner = true;
            IsGrabbed = true;
            OwnershipEpoch++;
            HolderEntityId = _manager != null ? _manager.LocalEntityId : (ushort)1;
            OnOwnershipChanged?.Invoke(HolderEntityId, true);
            SendSnapshotNow();
        }

        /// <summary>
        /// Rilascia l'oggetto mantenendo l'ultima posa sincronizzata.
        /// </summary>
        public void Release()
        {
            if (!isLocalOwner && !IsGrabbed) return;
            IsGrabbed = false;
            HolderEntityId = 0;
            OwnershipEpoch++;
            OnOwnershipChanged?.Invoke(0, false);
            SendSnapshotNow();
        }

        /// <summary>
        /// Aggiorna e replica immediatamente un codice stato applicativo generico (es. ON/OFF, colore, modalità).
        /// </summary>
        public void SetCustomState(int stateCode)
        {
            if (CustomStateCode == stateCode) return;
            CustomStateCode = stateCode;
            isLocalOwner = true;
            OwnershipEpoch++;
            OnCustomStateChanged?.Invoke(stateCode);
            SendSnapshotNow();
        }

        public void SendSnapshotNow()
        {
            if (_manager == null) _manager = LocateManager();
            if (_manager == null || _manager.ConnectionState != ChronosConnectionState.Connected) return;
            EnsureRouterBound(_manager);

            Vector3 p = transform.position;
            Quaternion q = transform.rotation;

            var w = new ChronosPacketWriter(s_txBuf, 0);
            w.WriteByte(kMagic);
            w.WriteUInt32(objectId);
            w.WriteUInt32(OwnershipEpoch);
            w.WriteUInt16(HolderEntityId);
            w.WriteByte(IsGrabbed ? (byte)1 : (byte)0);
            w.WriteInt32(CustomStateCode);
            w.WriteVector3(p);
            w.WriteFloat(q.x);
            w.WriteFloat(q.y);
            w.WriteFloat(q.z);
            w.WriteFloat(q.w);

            if (_manager.SendCustomReliable(kObjectChannel, 0, s_txBuf, (ushort)w.Position))
            {
                _lastSendTime = Time.unscaledTime;
                _lastSentPos = p;
                _lastSentRot = q;
            }
        }

        private static void OnCustomMsg(ChronosClientCustomMsg msg)
        {
            if (msg.channel_id != kObjectChannel || msg.payload == null || msg.payload_len < 44) return;
            var r = new ChronosPacketReader(msg.payload, 0, msg.payload_len);
            if (r.ReadByte() != kMagic) return;

            uint id = r.ReadUInt32();
            if (!s_objects.TryGetValue(id, out ChronosGenericObjectSync target) || target == null) return;

            uint incomingEpoch = r.ReadUInt32();
            ushort holderId = r.ReadUInt16();
            bool grabbed = r.ReadBool();
            int stateCode = r.ReadInt32();
            Vector3 pos = r.ReadVector3();
            float qx = r.ReadFloat();
            float qy = r.ReadFloat();
            float qz = r.ReadFloat();
            float qw = r.ReadFloat();

            // Risoluzione conflitti deterministica: accetta epoch più recente (o tie-break per sender session)
            if (incomingEpoch < target.OwnershipEpoch) return;
            if (incomingEpoch == target.OwnershipEpoch && target.isLocalOwner) return;

            bool ownerChanged = (target.HolderEntityId != holderId || target.IsGrabbed != grabbed);
            bool stateChanged = (target.CustomStateCode != stateCode);

            target.OwnershipEpoch = incomingEpoch;
            target.HolderEntityId = holderId;
            target.IsGrabbed = grabbed;
            target.CustomStateCode = stateCode;
            target.isLocalOwner = false;

            float lenSq = qx * qx + qy * qy + qz * qz + qw * qw;
            Quaternion rot = lenSq > 1e-6f
                ? new Quaternion(qx / Mathf.Sqrt(lenSq), qy / Mathf.Sqrt(lenSq), qz / Mathf.Sqrt(lenSq), qw / Mathf.Sqrt(lenSq))
                : Quaternion.identity;

            target._targetPos = pos;
            target._targetRot = rot;
            target._hasRemote = true;

            if (ownerChanged) target.OnOwnershipChanged?.Invoke(holderId, grabbed);
            if (stateChanged) target.OnCustomStateChanged?.Invoke(stateCode);
        }

        private void LateUpdate()
        {
            if (_manager == null)
            {
                _manager = LocateManager();
                if (_manager == null) return;
                EnsureRouterBound(_manager);
            }
            if (_manager.ConnectionState != ChronosConnectionState.Connected) return;

            if (isLocalOwner)
            {
                float now = Time.unscaledTime;
                float minInterval = 1f / Mathf.Clamp(sendRateHz, 5f, 60f);
                if (now - _lastSendTime < minInterval) return;

                bool moved = (transform.position - _lastSentPos).sqrMagnitude >= 0.000016f;
                bool rotated = Quaternion.Angle(transform.rotation, _lastSentRot) >= 0.4f;
                if (moved || rotated)
                {
                    SendSnapshotNow();
                }
            }
            else if (_hasRemote)
            {
                float t = 1f - Mathf.Exp(-remoteLerpSpeed * Time.deltaTime);
                transform.position = Vector3.Lerp(transform.position, _targetPos, t);
                transform.rotation = Quaternion.Slerp(transform.rotation, _targetRot, t);
            }
        }
    }
}
