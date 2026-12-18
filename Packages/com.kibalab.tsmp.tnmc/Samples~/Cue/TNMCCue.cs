using System;
using K13A.TSMP.TNMC;

public sealed class TNMCCue : TSMPNetworkTNMC
{
    public int cue;
    public int receivedCue;
    private int[] _value = new int[1];

    public override void TSMPBeforeEncode()
    {
        if (!transmit) return;
        BeginPortable();
        int at = FieldOffset(0);
        if (at < 0 || writeData.Length < at + 4) return;
        _value[0] = cue;
        Buffer.BlockCopy(_value, 0, writeData, at, 4);
        writeLengths[0] = 4;
        PublishPortable();
    }

    public override void OnTNMCPacket()
    {
        if (readLengths != null && readLengths[0] == 4)
            receivedCue = BitConverter.ToInt32(readData, FieldOffset(0));
    }
}
