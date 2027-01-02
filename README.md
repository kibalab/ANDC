<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/assets/ANDC-Badge-dark.svg">
  <img alt="ANDC" src=".github/assets/ANDC-Badge-light.svg" width="100%">
</picture>

[English](README.md) · [한국어](README.ko.md) · [日本語](README.ja.md)

**Adaptive Neural Data Compression (ANDC)** is a Unity library for compressing typed data in real time. Each update is an independent packet, so a receiver can resume decoding after a dropped packet without waiting for a keyframe.

It supports lossless identifiers, bounded errors for measurements and rotations, and optional learned predictors for correlated data. Decode a full frame in C# or read individual fields in HLSL.

[English manual](https://kibalab.github.io/ANDC/) · [한국어 문서](https://kibalab.github.io/ANDC/ko/) · [日本語ドキュメント](https://kibalab.github.io/ANDC/ja/) · [Releases](https://github.com/kibalab/ANDC/releases) · [Issues](https://github.com/kibalab/ANDC/issues)

## Install

In Unity 2022.3, open **Window > Package Manager > + > Add package from git URL**:

```text
https://github.com/kibalab/ANDC.git?path=/Packages/com.kibalab.andc#v0.4.0
```

For a local install, extract the [package ZIP](https://github.com/kibalab/ANDC/releases/download/v0.4.0/com.kibalab.andc-0.4.0.zip) outside `Assets` and select its `package.json` with **Add package from disk**. If you use assembly definitions, reference `K13A.ANDC`.

Start with **Samples > Data Loopback**. It works without training or model files. Python is only required if you choose to train a predictor.

For [pretrained models](https://kibalab.github.io/ANDC/models/#choose-model), open **Models** in the installed package. Try **Extended128** on both Humanoid rigs or **RepeatedLights** for eight controls repeated 16 times. Installing the package does not change existing streams.

## Encode and decode

Import `K13A.ANDC` and `UnityEngine`, then run this inside `Start()`. The sequence number is lossless. Each of the 64 normalized control levels may differ from its input by at most 0.002.

```csharp
var schema = new ANDCSchema(DecoderTarget.Portable,
    new ANDCField("sequence", FieldType.Int32),
    new ANDCField("levels", FieldType.Float32Array, 64)
    {
        policy = CompressionPolicy.ErrorBounded,
        tolerance = 0.002f
    });

var stream = new ANDCStream(schema);
var input = new ANDCFrame(schema);
var output = new ANDCFrame(schema);
var packet = new byte[schema.MaxPacketSize];
var levels = new float[64];
for (int i = 0; i < levels.Length; i++)
    levels[i] = i / 63f;

if (input.TrySet(0, 42) && input.TrySetArray(1, levels) &&
    stream.TryEncode(input, packet, out int size) &&
    stream.TryDecode(packet, size, output) &&
    output.TryGet(0, out int sequence) &&
    output.TryGetArray<float>(1, out var values))
{
    Debug.Log($"{sequence}: {values.Length} levels in {size} bytes");
}
```

The [runnable Unity example](https://kibalab.github.io/ANDC/quickstart/) encodes 260 bytes of values into **93 bytes**, including the packet header and CRC. The same schema produces 33 bytes for all zeros and 285 bytes when the first value of the ramp is outside the configured range. [How block selection works](https://kibalab.github.io/ANDC/compression/).

For continuous use, allocate once and send only the first `size` bytes after a successful encode. Each endpoint needs the same schema and any referenced model. No previous packet is required. The application owns transport, ordering and playback.

## Measurements

In a Unity 2022.3 Windows Mono Player test, 128 correlated lighting channels went from **512 B to 41.64 B on average** (37–153 B, 1,200 updates). Peak absolute error was 0.001986 against a 0.002 limit. A single Boolean grew from 1 B to 21 B in a separate test. These counts include framing but exclude shared weights and transport. [Results and methodology](https://kibalab.github.io/ANDC/benchmarks/) · [When to use ANDC](https://kibalab.github.io/ANDC/why/)

## Choose a workflow

| Task | Guide |
| --- | --- |
| Design a schema for controls, transforms, text or binary data | [C# API](https://kibalab.github.io/ANDC/csharp/) · [Types and policies](https://kibalab.github.io/ANDC/schema/) · [Streaming API](https://kibalab.github.io/ANDC/streaming/) |
| Compress correlated channels with a learned predictor | [Model internals](https://kibalab.github.io/ANDC/models/) · [Training](https://kibalab.github.io/ANDC/training/) · [Measurement](https://kibalab.github.io/ANDC/measurement/) |
| Capture and replay local joint rotations | [Humanoid poses](https://kibalab.github.io/ANDC/poses/) · [Model format](Packages/com.kibalab.andc/Documentation~/Humanoid.md) |
| Read a field without decoding an entire frame on the CPU | [Shader setup](https://kibalab.github.io/ANDC/shaders/) · [HLSL API](https://kibalab.github.io/ANDC/hlsl/) |
| Inspect or implement a packet reader | [Worked example](https://kibalab.github.io/ANDC/packets/) · [Bit-level specification](Packages/com.kibalab.andc/Documentation~/Data.md) |

[Packet pipeline](https://kibalab.github.io/ANDC/architecture/) · [Troubleshooting](https://kibalab.github.io/ANDC/troubleshooting/)

## Development

- [Unity package](Packages/com.kibalab.andc): runtime, editor tools, shaders, samples and optional Python trainers.
- [Validation project](Validation~): open with Unity 2022.3.22f1. It references the package from this checkout. The validation recordings are not included.
- [Tora manual](Website~/README.md): build and preview the English, Korean and Japanese documentation.

For a bug report, include the Unity and package versions, decoder target, field definitions, byte budget and a minimal failing input. For compression changes, compare packet sizes, reconstruction errors and rejected frames on the same input. Include a round-trip test with your pull request.

## License

[MIT](LICENSE.md) © 2026 KIBA_Labs.
