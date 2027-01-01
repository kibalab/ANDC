# Adaptive Neural Data Compression

ANDC is a compression model designed for **real-time data streaming**. It encodes each update of a motion capture rig, a bank of control channels or a set of sensor readings as an independent packet. If a packet is lost, the receiver can decode the next one without waiting for a keyframe.

The Unity library (0.2.0) supports exact values, bounded error and adjustable precision. Start without trained weights. For correlated channels, you can add a learned predictor and measure whether it reduces the packet size. Your application handles transport, ordering and playback timing.

Start with the [first packet](quickstart.md). It takes 64 floating-point channels and a sequence number through the C# encoder and decoder. No training data or weights are needed.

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

```text
Shared once      Ordered schema + optional model
                           |                 |
Each update    Values -> Encoder -> bytes -> Decoder -> Values
```

A packet carries a schema fingerprint, not its definition. Distribute the same schema and any model to both endpoints before sending bytes. A CPU decoder returns values in an `ANDCFrame`. A shader reads fields from a packet texture using a layout texture generated from the schema.

A model is optional for standard packets. The encoder can pack a block without running a predictor, even when one is assigned. It is the field's **policy** that decides which errors are acceptable.

[Repository](https://github.com/kibalab/ANDC) · [Release 0.2.0](https://github.com/kibalab/ANDC/releases/tag/v0.2.0)
