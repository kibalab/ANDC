# Your first packet

## Install the package {#install-the-package}

In Unity 2022.3, open **Window > Package Manager**, select **+ > Add package from git URL** and enter:

```text
https://github.com/kibalab/ANDC.git?path=/Packages/com.kibalab.andc#v0.3.0
```

Alternatively, extract the [package ZIP](https://github.com/kibalab/ANDC/releases/download/v0.3.0/com.kibalab.andc-0.3.0.zip) into a persistent folder outside `Assets`. Use **Add package from disk** and select its `package.json`. Use one installation method per project.

The runtime requires Unity's animation module and a little-endian host. If your script is in a custom assembly, reference `K13A.ANDC` in its assembly definition. The namespace has the same name. Python is only needed for training.

## Run a round trip {#run-a-round-trip}

Create `Assets/ChannelLoopback.cs` with the full code below. After Unity compiles it, attach `ChannelLoopback` to an active GameObject and enter Play Mode. The two fields use different policies: the sequence is exact and each level may differ by up to 0.002 on a scale from 0 to 1.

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

Look for this line in the Console:

```text
Sequence 42: 93 B, peak error 0.001867
```

The sequence uses 4 bytes and the levels use 256 before encoding. The [93 B packet](packets.md#trace-the-93-b-example) includes the header and CRC.

## Change the input {#change-the-input}

Stop Play Mode between tests. Remove the loop that fills `levels` and run again: the 64 zeros take **33 B** including the sequence and framing. Restore the loop and insert `levels[0] = 1.5f;` immediately after it. Expect **285 B**. The value exceeds the default range, so the encoder stores [the whole array as raw floats](compression.md).

## Run Data Loopback without a model {#data-loopback}

For a continuous test, import **Data Loopback** under **Package Manager > ANDC > Samples**. Add `ANDCDataLoopback` to a GameObject. Assign two different transforms with matching parent spaces to **Source** and **Destination**. Move and rotate the source in Play Mode. The destination copies the source's local position and rotation; scale stays unchanged. To [measure](measurement.md), choose **Measure Next 300 Frames** from the component menu during playback. This runs a second encode and decode per update.
