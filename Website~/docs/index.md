# Adaptive Neural Data Compression

ANDC is a compression model designed for **real-time data streaming**. It encodes each update of a motion capture rig, a bank of control channels or a set of sensor readings as an independent packet. If a packet is lost, the receiver can decode the next one without waiting for a keyframe.

The Unity library (0.3.0) supports exact values, bounded error and adjustable precision. Start without trained weights. For correlated channels, you can add a learned predictor and measure whether it reduces the packet size. Your application handles transport, ordering and playback timing.

Start with the [first packet](quickstart.md). It takes 64 floating-point channels and a sequence number through the C# encoder and decoder. No training data or weights are needed.

[When to use ANDC](why.md) · [How it works](architecture.md) · [C# API](csharp.md) · [HLSL API](hlsl.md)

In the first example, 260 B becomes 93 B for a ramp, but **285 B** with one out-of-range value. Check [benchmarks](benchmarks.md) and [troubleshooting](troubleshooting.md) before choosing a budget.

## Choose a path {#choose-a-path}

| I need to… | Start here |
| --- | --- |
| Preserve identifiers exactly but allow small changes in measurements | [Field types and error limits](schema.md) |
| Reuse buffers, skip missing fields or reject bad packets | [Streaming API](streaming.md) |
| Understand why packet size varies with the input | [Block selection and quantization](compression.md) |
| Fit a predictor for correlated channels | [Training data and models](training.md) |
| Reconstruct a rig within a joint angle limit | [Humanoid poses](poses.md) |
| Look up a field in a material | [Shader decoding](shaders.md) |
| Write a packet inspector | [Binary layouts](packets.md) |
| Compare a model to a baseline | [Measurement and diagnostics](measurement.md) |

## What goes on the wire? {#what-goes-on-the-wire}

```mermaid
flowchart TD
    Config["Config"] --> Encode["Encode"]
    Input["Input"] --> Encode
    Encode --> Packet["Packet bytes"]
    Packet --> Decode["Decode"]
    Config --> Decode
    Decode --> Output["Restored values"]
```

Share the ordered schema and optional model once. Only the packet bytes travel with each update.

Standard and Compact packets identify a shared schema by fingerprint. Dedicated AND1/AND2 packets identify a model instead. C# decodes to a frame; shaders can read individual fields from a packet texture.

A model is optional for standard packets. The encoder can pack a block without running a predictor, even when one is assigned. It is the field's **policy** that decides which errors are acceptable.

[Repository](https://github.com/kibalab/ANDC) · [Release 0.3.0](https://github.com/kibalab/ANDC/releases/tag/v0.3.0)
