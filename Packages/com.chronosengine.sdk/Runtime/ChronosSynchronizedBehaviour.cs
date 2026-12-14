using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace ChronosEngine.Unity
{
    /// <summary>
    /// Value-type binary writer zero-alloc per ChronosSynchronizedBehaviour (fino a 512 byte).
    /// </summary>
    public struct ChronosPacketWriter
    {
        private readonly byte[] _buf;
        private int _pos;

        public ChronosPacketWriter(byte[] backingBuffer, int startOffset)
        {
            _buf = backingBuffer;
            _pos = startOffset;
        }

        public int Position => _pos;

        public void WriteByte(byte v)
        {
            _buf[_pos++] = v;
        }

        public void WriteBool(bool v)
        {
            _buf[_pos++] = v ? (byte)1 : (byte)0;
        }

        public void WriteUInt16(ushort v)
        {
            _buf[_pos++] = (byte)(v & 0xFFu);
            _buf[_pos++] = (byte)((v >> 8) & 0xFFu);
        }

        public void WriteInt32(int v)
        {
            WriteUInt32((uint)v);
        }

        public void WriteUInt32(uint v)
        {
            _buf[_pos++] = (byte)(v & 0xFFu);
            _buf[_pos++] = (byte)((v >> 8) & 0xFFu);
            _buf[_pos++] = (byte)((v >> 16) & 0xFFu);
            _buf[_pos++] = (byte)((v >> 24) & 0xFFu);
        }

        public void WriteFloat(float v)
        {
            WriteUInt32((uint)BitConverter.SingleToInt32Bits(v));
        }

        public void WriteVector3(Vector3 v)
        {
            WriteFloat(v.x);
            WriteFloat(v.y);
            WriteFloat(v.z);
        }

        public void WriteShortUtf8(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                _buf[_pos++] = 0;
                return;
            }
            int written = Encoding.UTF8.GetBytes(s, 0, Mathf.Min(s.Length, 64), _buf, _pos + 1);
            _buf[_pos] = (byte)written;
            _pos += 1 + written;
        }
    }

    /// <summary>
    /// Value-type binary reader zero-alloc per ChronosSynchronizedBehaviour.
    /// </summary>
    public struct ChronosPacketReader
    {
        private readonly byte[] _buf;
        private int _pos;
        private readonly int _end;

        public ChronosPacketReader(byte[] backingBuffer, int startOffset, int length)
        {
            _buf = backingBuffer;
            _pos = startOffset;
            _end = Mathf.Min(backingBuffer.Length, startOffset + length);
        }

        public int Remaining => _end - _pos;

        public byte ReadByte() => _pos < _end ? _buf[_pos++] : (byte)0;
        public bool ReadBool() => ReadByte() != 0;

        public ushort ReadUInt16()
        {
            if (_pos + 2 > _end) return 0;
            ushort v = (ushort)(_buf[_pos] | (_buf[_pos + 1] << 8));
            _pos += 2;
            return v;
        }

        public uint ReadUInt32()
        {
            if (_pos + 4 > _end) return 0;
            uint v = (uint)(_buf[_pos] | (_buf[_pos + 1] << 8) | (_buf[_pos + 2] << 16) | (_buf[_pos + 3] << 24));
            _pos += 4;
            return v;
        }

        public int ReadInt32() => (int)ReadUInt32();
        public float ReadFloat() => BitConverter.Int32BitsToSingle((int)ReadUInt32());
        public Vector3 ReadVector3() => new Vector3(ReadFloat(), ReadFloat(), ReadFloat());

        public string ReadShortUtf8()
        {
            byte len = ReadByte();
            if (len == 0 || _pos + len > _end) return string.Empty;
            string s = Encoding.UTF8.GetString(_buf, _pos, len);
            _pos += len;
            return s;
        }
    }

    /// <summary>
    /// Base class ad alto livello (stile NetworkBehaviour, zero boilerplate e zero GC alloc per tick)
    /// per sincronizzare stati custom di gameplay (porte, inventario, obiettivi, boss state) su channel 15.
    /// </summary>
    public abstract class ChronosSynchronizedBehaviour : MonoBehaviour
    {
        public const ushort kStateSyncChannel = 15;
        private const byte kStateMagic = 0xC8;
        private const int kHeaderBytes = 9; // magic(1) + objectId(4) + dirtyBits(4)

        [Header("Network State Identity")]
        public uint networkObjectId = 2001;
        public bool isOwner = false;
        [Range(0.02f, 2.0f)]
        public float minSyncIntervalSec = 0.05f;

        private static readonly Dictionary<uint, ChronosSynchronizedBehaviour> s_behaviours =
            new Dictionary<uint, ChronosSynchronizedBehaviour>(128);
        private static ChronosNetworkManager s_boundManager;
        private static readonly byte[] s_outBuffer = new byte[512];

        private ChronosNetworkManager _manager;
        private uint _dirtyMask;
        private float _lastFlushTime;

        protected ChronosNetworkManager NetworkManager => _manager;

        public void MarkDirty(uint dirtyBits = 1u)
        {
            _dirtyMask |= (dirtyBits == 0u ? 1u : dirtyBits);
        }

        protected virtual void OnEnable()
        {
            _manager = LocateManager();
            if (networkObjectId != 0)
            {
                s_behaviours[networkObjectId] = this;
                BindRouter(_manager);
            }
        }

        protected virtual void OnDisable()
        {
            if (networkObjectId != 0 && s_behaviours.TryGetValue(networkObjectId, out var cur) && cur == this)
            {
                s_behaviours.Remove(networkObjectId);
            }
        }

        protected virtual void LateUpdate()
        {
            if (!isOwner || _dirtyMask == 0u) return;
            if (_manager == null)
            {
                _manager = LocateManager();
                if (_manager == null) return;
                BindRouter(_manager);
            }
            if (_manager.ConnectionState != ChronosConnectionState.Connected) return;

            float now = Time.unscaledTime;
            if (now - _lastFlushTime < minSyncIntervalSec) return;

            s_outBuffer[0] = kStateMagic;
            var headerWriter = new ChronosPacketWriter(s_outBuffer, 1);
            headerWriter.WriteUInt32(networkObjectId);
            headerWriter.WriteUInt32(_dirtyMask);

            var payloadWriter = new ChronosPacketWriter(s_outBuffer, kHeaderBytes);
            OnSerializeState(ref payloadWriter, _dirtyMask);
            int totalBytes = payloadWriter.Position;

            if (totalBytes <= 512 && _manager.SendCustomReliable(kStateSyncChannel, 0, s_outBuffer, (ushort)totalBytes))
            {
                _dirtyMask = 0u;
                _lastFlushTime = now;
            }
        }

        protected abstract void OnSerializeState(ref ChronosPacketWriter writer, uint dirtyBits);
        protected abstract void OnDeserializeState(ref ChronosPacketReader reader, uint dirtyBits, ushort senderSession);

        private static ChronosNetworkManager LocateManager()
        {
#if UNITY_2022_2_OR_NEWER
            return UnityEngine.Object.FindFirstObjectByType<ChronosNetworkManager>();
#else
            return UnityEngine.Object.FindObjectOfType<ChronosNetworkManager>();
#endif
        }

        private static void BindRouter(ChronosNetworkManager mgr)
        {
            if (mgr == null || s_boundManager == mgr) return;
            if (s_boundManager != null)
            {
                s_boundManager.OnCustomReliableMessage -= DispatchIncomingMessage;
            }
            s_boundManager = mgr;
            s_boundManager.OnCustomReliableMessage += DispatchIncomingMessage;
        }

        private static void DispatchIncomingMessage(ChronosClientCustomMsg msg)
        {
            if (msg.channel_id != kStateSyncChannel || msg.payload_len < kHeaderBytes || msg.payload == null) return;
            if (msg.payload[0] != kStateMagic) return;

            var headerReader = new ChronosPacketReader(msg.payload, 1, msg.payload_len - 1);
            uint objId = headerReader.ReadUInt32();
            uint dirtyBits = headerReader.ReadUInt32();

            if (!s_behaviours.TryGetValue(objId, out var target) || target == null || target.isOwner) return;

            var bodyReader = new ChronosPacketReader(msg.payload, kHeaderBytes, msg.payload_len - kHeaderBytes);
            target.OnDeserializeState(ref bodyReader, dirtyBits, msg.sender_session);
        }
    }
}
