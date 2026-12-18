using K13A.ANDC;
using UnityEngine;

public sealed class ANDCLoopback : MonoBehaviour
{
    public ANDCHumanoid sender;
    public ANDCHumanoid receiver;
    private byte[] _packet;

    private void LateUpdate()
    {
        if (!sender || !receiver || sender == receiver || !sender.Model || sender.Model != receiver.Model)
        {
            Debug.LogError("Assign two different humanoids using the same ANDC model.", this);
            enabled = false;
            return;
        }
        if (_packet == null || _packet.Length != sender.Model.PacketSize)
            _packet = new byte[sender.Model.PacketSize];
        if (sender.TryEncode(_packet, out int length) && receiver.TryApply(_packet, length)) return;
        Debug.LogError("ANDC loopback failed. Check the rig and model bone layout.", this);
        enabled = false;
    }
}
