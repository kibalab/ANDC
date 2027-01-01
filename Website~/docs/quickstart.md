# Your first packet

## Install the package {#install-the-package}

In Unity 2022.3, open **Window > Package Manager**, select **+ > Add package from git URL** and enter:

```text
https://github.com/kibalab/ANDC.git?path=/Packages/com.kibalab.andc#v0.2.0
```

Alternatively, extract the [package ZIP](https://github.com/kibalab/ANDC/releases/download/v0.2.0/com.kibalab.andc-0.2.0.zip) into a persistent folder outside `Assets`. Use **Add package from disk** and select its `package.json`. Use one installation method per project.

The runtime requires Unity's animation module and a little-endian host. If your script is in a custom assembly, reference `K13A.ANDC` in its assembly definition. The namespace has the same name. Python is only needed for training.

## Run a round trip {#run-a-round-trip}

Create `ChannelLoopback.cs`, attach the component to an active GameObject and enter Play Mode. The two fields use different policies: the sequence is exact and each level may differ by up to 0.002 on a scale from 0 to 1.

```csharp
using K13A.ANDC;
using UnityEngine;

public sealed class ChannelLoopback : MonoBehaviour
{
    void Start()
    {
        var schema = new ANDCSchema(DecoderTarget.Portable,
            new ANDCField("sequence", FieldType.Int32),
            new ANDCField("levels", FieldType.Float32Array, 64)
            {
                policy = CompressionPolicy.ErrorBounded,
                tolerance = 0.002f
            });

        var stream = new ANDCStream(schema);
        var source = new ANDCFrame(schema);
        var result = new ANDCFrame(schema);
        var packet = new byte[schema.MaxPacketSize];
        var levels = new float[64];
        for (int i = 0; i < levels.Length; i++)
            levels[i] = i / 63f;

        if (!source.TrySet(0, 42) || !source.TrySetArray(1, levels) ||
            !stream.TryEncode(source, packet, out int size) ||
            !stream.TryDecode(packet, size, result) ||
            !result.TryGet(0, out int sequence) ||
            !result.TryGetArray<float>(1, out var decoded) ||
            decoded.Length != levels.Length)
        {
            Debug.LogError("ANDC round trip failed");
            return;
        }

        float peak = 0;
        for (int i = 0; i < levels.Length; i++)
            peak = Mathf.Max(peak, Mathf.Abs(levels[i] - decoded[i]));
        Debug.Log($"Sequence {sequence}: {size} B, peak error {peak:F6}");
    }
}
```

The Console should report `Sequence 42: 93 B` and a peak error below 0.002. `B` means bytes. The 260 B source contains four bytes for the sequence number and 256 for the levels. The [packet breakdown](packets.md) accounts for the remaining overhead.

## Change the input {#change-the-input}

Remove the loop that initializes the levels. The 64 zeros now form a constant block. Then restore the loop and set `levels[0] = 1.5f;` after it. The same schema now needs an exact representation for this out-of-range block. See [why the encoder changes modes](compression.md).

For a continuous example, import **Data Loopback** from the package's **Samples** tab. Add `ANDCDataLoopback` to a GameObject, assign two different transforms with matching parent spaces, and move the source in Play Mode. The destination follows its local transform. The component's **Measure Next 300 Frames** action performs extra work; use it for [analysis](measurement.md), not production timing.
