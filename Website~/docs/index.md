# Adaptive Neural Data Compression

ANDC 0.2.0 is a Unity library that turns a set of typed values into one independently decodable byte packet. A receiver can read the next packet even if it missed the previous one. The application supplies the transport, ordering and timing.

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
