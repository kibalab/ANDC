using K13A.TNMC;
using UnityEngine;

public sealed class TNMCLoopback : MonoBehaviour
{
    public TNMCHumanoid sender;
    public TNMCHumanoid receiver;
    private byte[] _packet;

    private void LateUpdate()
    {
        if (!sender || !receiver || sender == receiver || !sender.Model || sender.Model != receiver.Model)
        {
            Debug.LogError("Assign two different humanoids using the same TNMC model.", this);
            enabled = false;
            return;
        }
        if (_packet == null || _packet.Length != sender.Model.PacketSize)
            _packet = new byte[sender.Model.PacketSize];
        if (sender.TryEncode(_packet, out int length) && receiver.TryApply(_packet, length)) return;
        Debug.LogError("TNMC loopback failed. Check the rig and model bone layout.", this);
        enabled = false;
    }
}
