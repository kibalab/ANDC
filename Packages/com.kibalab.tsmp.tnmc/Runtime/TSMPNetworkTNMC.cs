using K13A.TSMP.Udon;
using UnityEngine;

#if !COMPILER_UDONSHARP
using K13A.TNMC;
#endif

namespace K13A.TSMP.TNMC
{
    [AddComponentMenu("TSMP/Network/TNMC Stream")]
    public class TSMPNetworkTNMC : TSMPNetworkBehaviour
    {
        public bool transmit = true;
        public bool receive = true;

        [HideInInspector, TransSync("tnmc.data", Direction = NetworkSyncDirection.SendOnly, EnabledBy = nameof(transmit))]
        public byte[] outgoing;

        [HideInInspector, TransSync("tnmc.data", Direction = NetworkSyncDirection.ReceiveOnly, EnabledBy = nameof(receive))]
        public byte[] incoming;

        [System.NonSerialized] public int receivedPackets;

        public override void OnTSMPVariableChanged(uint variableHash)
        {
            if (!receive || !IsTSMPActive() || receiveInterpolation == ReceiveInterpolationMode.None ||
                incoming == null || incoming.Length < 20) return;
            base.OnTSMPVariableChanged(variableHash);
            receivedPackets++;
            OnTNMCPacket();
        }

        public virtual void OnTNMCPacket() { }

        public override void ResetReceiveState()
        {
            incoming = null;
            receivedPackets = 0;
        }

#if !COMPILER_UDONSHARP
        [System.NonSerialized] private byte[] _scratch;
        [System.NonSerialized] private readonly byte[][] _packets = new byte[8][];
        [System.NonSerialized] private int _next;

        public bool TryPublish(TNMCStream stream, TNMCFrame frame, int budget = 65535)
        {
            if (!transmit || !IsTSMPActive() || stream == null || frame == null || budget < 20) return false;
            int max = frame.Schema.MaxPacketSize;
            if (_scratch == null || _scratch.Length < max) _scratch = new byte[max];
            if (!stream.TryEncode(frame, _scratch, 0, System.Math.Min(max, budget), out int size)) return false;
            if (outgoing == null || outgoing.Length != size)
            {
                byte[] cached = null;
                foreach (var buffer in _packets)
                    if (buffer != null && buffer.Length == size) { cached = buffer; break; }
                if (cached == null)
                {
                    cached = new byte[size];
                    _packets[_next] = cached;
                    _next = (_next + 1) % _packets.Length;
                }
                outgoing = cached;
            }
            System.Buffer.BlockCopy(_scratch, 0, outgoing, 0, size);
            return true;
        }

        public bool TryRead(TNMCStream stream, TNMCFrame frame) =>
            receive && IsTSMPActive() && receiveInterpolation != ReceiveInterpolationMode.None &&
            stream != null && incoming != null && stream.TryDecode(incoming, incoming.Length, frame);
#endif
    }
}
