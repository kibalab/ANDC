using K13A.TSMP.Udon;
using UnityEngine;

#if !COMPILER_UDONSHARP
using K13A.ANDC;
#endif

namespace K13A.TSMP.ANDC
{
    [AddComponentMenu("TSMP/Network/ANDC Stream")]
    public class TSMPNetworkANDC : TSMPNetworkBehaviour
    {
        public bool transmit = true;
        public bool receive = true;
        [HideInInspector] public string portableProfileGuid;
        [HideInInspector] public int[] portableLayout;
        [HideInInspector] public int[] compactEnvelope;
        [System.NonSerialized] public byte[] readData;
        [System.NonSerialized] public int[] readLengths;
        [System.NonSerialized] public int invalidPackets;
        [System.NonSerialized] public byte[] writeData;
        [System.NonSerialized] public int[] writeLengths;
        [System.NonSerialized] public int precisionCap = 24;
        [System.NonSerialized] public bool publishSucceeded;
        private byte[] _packet;
        private byte[][] _cache;
        private int _slot;
        private byte[] _nextData;
        private int[] _nextLengths;
        private uint[] _crc;

        [HideInInspector, TransSync("andc.data", Direction = NetworkSyncDirection.SendOnly, EnabledBy = nameof(transmit))]
        public byte[] outgoing;

        [HideInInspector, TransSync("andc.data", Direction = NetworkSyncDirection.ReceiveOnly, EnabledBy = nameof(receive))]
        public byte[] incoming;

        [System.NonSerialized] public int receivedPackets;

        public override void OnTSMPVariableChanged(uint variableHash)
        {
            if (!receive || !IsTSMPActive() || receiveInterpolation == ReceiveInterpolationMode.None) return;
            if (incoming == null || (portableLayout != null && portableLayout.Length > 0
                    ? incoming.Length < 20 || !DecodePortable() : !ValidEnvelope()))
            {
                invalidPackets++;
                return;
            }
            base.OnTSMPVariableChanged(variableHash);
            receivedPackets++;
            OnANDCPacket();
        }

        public virtual void OnANDCPacket() { }

        private bool ValidEnvelope()
        {
            if (compactEnvelope != null && compactEnvelope.Length > 0)
            {
                if (compactEnvelope.Length != 4 || incoming.Length < 13 || incoming.Length < compactEnvelope[2] ||
                    incoming.Length > compactEnvelope[3] || System.BitConverter.ToInt32(incoming, 0) != compactEnvelope[0] ||
                    System.BitConverter.ToInt32(incoming, 4) != compactEnvelope[1]) return false;
            }
            else if (incoming.Length < 20 || System.BitConverter.ToInt32(incoming, 0) != PortableWire.Magic ||
                     System.BitConverter.ToUInt16(incoming, 12) != incoming.Length) return false;
            _crc = Crc32Runtime.EnsureTable(_crc);
            int end = incoming.Length - 4;
            return Crc32Runtime.Compute(incoming, 0, end, _crc) == System.BitConverter.ToUInt32(incoming, end);
        }

        private bool HasLayout()
        {
            if (portableLayout == null || portableLayout.Length < PortableLayout.First) return false;
            int count = portableLayout[PortableLayout.Count];
            return count > 0 && count <= 256 && portableLayout.Length == PortableLayout.First + count * PortableLayout.Step;
        }

        public void BeginPortable()
        {
            publishSucceeded = false;
            if (!HasLayout()) return;
            int count = portableLayout[PortableLayout.Count];
            int capacity = portableLayout[PortableLayout.RawSize];
            if (writeData == null || writeData.Length != capacity) writeData = new byte[capacity];
            if (writeLengths == null || writeLengths.Length != count) writeLengths = new int[count];
            for (int i = 0; i < count; i++) writeLengths[i] = -1;
        }

        public void PublishPortable()
        {
            publishSucceeded = false;
            if (!transmit || !IsTSMPActive() || !HasLayout()) return;
            int size = portableLayout[PortableLayout.MaxSize];
            if (_packet == null || _packet.Length != size) _packet = new byte[size];
            _crc = Crc32Runtime.EnsureTable(_crc);
            int bytes = PortableWriter.Encode(portableLayout, writeData, writeLengths, _packet, precisionCap, _crc);
            if (bytes == 0) return;
            Publish(bytes);
            publishSucceeded = true;
        }

        private void Publish(int size)
        {
            if (outgoing == null || outgoing.Length != size)
            {
                if (_cache == null) _cache = new byte[8][];
                byte[] cached = null;
                for (int i = 0; i < _cache.Length; i++)
                {
                    byte[] item = _cache[i];
                    if (item == null || item.Length != size) continue;
                    cached = item;
                    break;
                }
                if (cached == null)
                {
                    cached = new byte[size];
                    _cache[_slot] = cached;
                    _slot = (_slot + 1) % _cache.Length;
                }
                outgoing = cached;
            }
            System.Buffer.BlockCopy(_packet, 0, outgoing, 0, size);
        }

        public int FieldOffset(int field)
        {
            if (!HasLayout() || field < 0 || field >= portableLayout[PortableLayout.Count]) return -1;
            return portableLayout[PortableLayout.First + field * PortableLayout.Step + PortableLayout.Offset];
        }

        private bool DecodePortable()
        {
            if (!HasLayout()) return false;
            int count = portableLayout[PortableLayout.Count];
            int size = portableLayout[PortableLayout.RawSize];
            if (_nextData == null || _nextData.Length != size || _nextLengths == null || _nextLengths.Length != count)
            {
                _nextData = new byte[size];
                _nextLengths = new int[count];
            }
            _crc = Crc32Runtime.EnsureTable(_crc);
            if (!PortableReader.Decode(portableLayout, incoming, _crc, _nextData, _nextLengths)) return false;
            byte[] previousData = readData;
            int[] previousLengths = readLengths;
            readData = _nextData;
            readLengths = _nextLengths;
            _nextData = previousData;
            _nextLengths = previousLengths;
            return true;
        }

        public override void ResetReceiveState()
        {
            incoming = null;
            receivedPackets = 0;
            invalidPackets = 0;
            readData = null;
            readLengths = null;
        }

#if !COMPILER_UDONSHARP
        public void SetCompactEnvelope(ANDCSchema schema)
        {
            if (schema == null)
            {
                compactEnvelope = System.Array.Empty<int>();
                return;
            }
            if (!schema.IsCompact) throw new System.ArgumentException("Select a Compact schema.");
            portableLayout = System.Array.Empty<int>();
            compactEnvelope = new[]
            {
                unchecked((int)schema.Fingerprint), unchecked((int)(schema.Fingerprint >> 32)),
                schema.MinPacketSize, schema.MaxPacketSize
            };
        }

        public bool TryPublish(ANDCStream stream, ANDCFrame frame, int budget = 65535)
        {
            if (!transmit || !IsTSMPActive() || stream == null || frame == null || budget < 0) return false;
            int max = frame.Schema.MaxPacketSize;
            if (_packet == null || _packet.Length < max) _packet = new byte[max];
            if (!stream.TryEncode(frame, _packet, 0, System.Math.Min(max, budget), out int size)) return false;
            Publish(size);
            return true;
        }

        public bool TryRead(ANDCStream stream, ANDCFrame frame) =>
            receive && IsTSMPActive() && receiveInterpolation != ReceiveInterpolationMode.None &&
            stream != null && incoming != null && stream.TryDecode(incoming, incoming.Length, frame);
#endif
    }
}
