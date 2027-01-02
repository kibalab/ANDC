# Adaptive Neural Data Compression

ANDC is a Unity library for encoding a set of values into one packet per update. A packet can contain exact IDs, sensor readings with an error limit and joint rotations. The library does not send packets or schedule playback.

[Encode your first packet](quickstart.md) with ANDC 0.4.0. The example needs no trained model. It stores a sequence number and 64 levels in **93 bytes**. Change just one level and the packet can take **285 bytes**.

## Choose a path {#choose-a-path}

| I need to… | Start here |
| --- | --- |
| Preserve identifiers exactly but allow small changes in measurements | [Field types and error limits](schema.md) |
| Reuse buffers, skip missing fields or reject bad packets | [Streaming API](streaming.md) |
| Understand why packet size varies with the input | [Block selection and quantization](compression.md) |
| Find out what ships with ANDC and where to assign a `.andc` file | [Model selection and file formats](models.md#choose-model) |
| Fit a predictor for correlated channels | [Training data and models](training.md) |
| Reconstruct a rig within a joint angle limit | [Humanoid poses](poses.md) |
| Look up a field in a material | [Shader decoding](shaders.md) |
| Write a packet inspector | [Binary layouts](packets.md) |
| Compare a model to a baseline | [Measurement and diagnostics](measurement.md) |

## What goes on the wire? {#what-goes-on-the-wire}

Both endpoints need the same ordered schema and, if used, the same model. Each packet carries an identifier, not a copy of the schema or weights. Losing a packet does not prevent decoding the next one. See [when that matters](why.md) and [how the decoder chooses a layout](architecture.md).

[C# API](csharp.md) · [HLSL API](hlsl.md) · [Benchmarks](benchmarks.md) · [Troubleshooting](troubleshooting.md)

[Repository](https://github.com/kibalab/ANDC) · [Release 0.4.0](https://github.com/kibalab/ANDC/releases/tag/v0.4.0)
