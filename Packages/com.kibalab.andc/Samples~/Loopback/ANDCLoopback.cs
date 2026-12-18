using K13A.ANDC;
using UnityEngine;

public sealed class ANDCLoopback : MonoBehaviour
{
    public ANDCHumanoid sender;
    public ANDCHumanoid receiver;
    private byte[] _packet;
    private bool _failed;

    private void LateUpdate()
    {
        if (!sender || !receiver || sender == receiver || !sender.Model || sender.Model != receiver.Model)
        {
            Debug.LogError("Assign two different humanoids using the same ANDC model.", this);
            enabled = false;
            return;
        }
        int capacity = sender.MaxPacketSize;
        if (_packet == null || _packet.Length != capacity)
            _packet = new byte[capacity];
        if (sender.TryEncode(_packet, out int length) && receiver.TryApply(_packet, length))
        {
            _failed = false;
            return;
        }
        if (!_failed)
            Debug.LogWarning("ANDC frame skipped. Check the rigs, matching layouts and packet limit.", this);
        _failed = true;
    }
}
