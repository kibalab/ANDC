# Model internals and files

A `.andc` file contains shared parameters. Training consumes many examples; inference consumes one update. No sample history or Python runtime is required in the Player. [Train and import a model](training.md)

## Prediction {#prediction}

```mermaid
flowchart TD
    Encode["Encoder [1, x]"] --> Quantize["Quantize"]
    Quantize -->|Latent bytes| Unpack["Unpack z"]
    Unpack --> Decode["Decoder [1, z, z*z]"]
    Decode --> Prediction["Prediction"]
```

1. Numeric channels enter in training order. For rotations, compute `Quaternion.Inverse(reference) * localRotation.normalized` per joint. Choose the relative quaternion `(v,w)` with `w >= 0` and map it to `4v / (1+w)`. This gives three features per joint. Rotations near 180° from the reference can cross a discontinuity.
2. An affine map produces K latent values. AND2 and ANDV share a bit width (2…12) per four values and a scale per block of up to 16. Widths come from the model; exponents travel with each update. AND1 instead quantizes tanh activations into bytes.
3. The decoder combines `z` and its elementwise square. A linear model stores zeros in the squared columns so the runtime can skip that work. The encoder evaluates the **quantized** reconstruction. The [packet policy](architecture.md#formats) determines whether to add corrections, fall back or reject. Training loss alone is not an error bound.

## Binary layouts {#files}

Little-endian. Magic is four ASCII bytes. J = mapped joints excluding Hips; N = features; K = latent width. Quaternions are four Float32 values in xyzw order.

Each table lists fields in file order. `u8` and `u32` are unsigned integers of 1 and 4 bytes. `quat` occupies 16 bytes.

### ANDP {#andp}

Training capture, not a model. The header and bone IDs appear once. Each frame adds one `localRotation` array in the same bone order.

| Field | Type (size) |
| --- | --- |
| Magic | `ANDP` (4 B) |
| `J` | `u32` (4 B) |
| `boneId` | `u8[J]` (J B) |
| `localRotation` | `quat[J]` (16 × J B) |

### ANDV {#andv}

A numeric model (`rotations = 0`) stores the matrices directly after `width`. A rotation model (`rotations = 1`) inserts one reference quaternion per three features.

| Field | Type |
| --- | --- |
| Magic | `ANDV` |
| `N` | `u32` |
| `K` | `u32` |
| `rotations` | `u32` |
| `width` | `u8[K/4]` |
| `reference` | `quat[N/3]` (rotations only) |
| [Matrices](#matrices) | `Float32` |

### AND1 / AND2 {#and1-and2}

The column headers are the four-byte file signatures. Both formats use `N = 3J`. Only AND2 stores a correction limit and bit widths. A dash means no bytes are stored.

| AND1 | AND2 |
| --- | --- |
| `J` (u32) | `J` (u32) |
| `K` (u32) | `K` (u32) |
| `boneId` (u8[J]) | `boneId` (u8[J]) |
| - | `maxCorrections` (u8) |
| - | `width` (u8[K/4]) |
| `reference` (quat[J]) | `reference` (quat[J]) |
| [Matrices](#matrices) | [Matrices](#matrices) |

### Matrices {#matrices}

ANDV, AND1 and AND2 store the encoder matrix first, then the decoder matrix. Both are row-major Float32, with the bias first in each row. They are shared model data, not part of a [packet](packets.md).

| Matrix | Rows × columns |
| --- | --- |
| Encoder | K × (N + 1) |
| Decoder | N × (2K + 1) |

## Multiple predictors {#model-selection}

Use `WithAlternatives` on a single Compact/2 schema. Add one to three different predictors of the same shape and meaning. Verify channel and joint order yourself. Both endpoints need all candidates. Recreate GPU layouts and use the matching shader include.

Here `primary`, `second` and `third` are three imported AND2 assets (`ANDCModel`), not three references to the same file. Run this once with `using K13A.ANDC;` and `using UnityEngine;`. Omit the last line for CPU-only decoding; otherwise destroy the layout texture on teardown.

This example sends the primary model’s reference pose with a 256 B cap. The two local candidate indices should match because both lists are in the same order.

```csharp
var schema = ANDCSchema.BoundedPose(primary.VectorModel, .25f)
    .WithAlternatives(second.VectorModel, third.VectorModel);
var tx = new ANDCStream(schema) { SelectionInterval = 30 };
var rx = new ANDCStream(schema);
var input = new ANDCFrame(schema);
var output = new ANDCFrame(schema);
var joints = new Quaternion[primary.JointCount];
for (int i = 0; i < joints.Length; i++)
    joints[i] = primary.Reference(i);

var packet = new byte[256];
if (!input.TrySet(0, Vector3.up) ||
    !input.TrySet(1, Quaternion.identity) ||
    !input.TrySetArray(2, joints) ||
    !tx.TryEncode(input, packet, 0, packet.Length, out int size) ||
    !rx.TryDecode(packet, size, output))
    throw new System.InvalidOperationException("Pose round trip failed");

Debug.Log($"Candidate {tx.LastCandidate} -> {rx.LastCandidate}, {size} B");
var layout = ANDCShaderLayout.Create(schema);
```

The default interval of 1 chooses the smallest successful encoding within the byte budget. Ties favor the first candidate. With a longer interval the sender reuses the winner, immediately searching again if it does not fit. This can save CPU but raise the peak size. Set the actual limit in `TryEncode`, not just the interval. The primary model determines the initial `QuantizeCorrections` setting for all candidates.

`LastCandidate` is the zero-based local index after success. `schema.Candidate(i).Fingerprint` identifies the selected schema; `schema.Fingerprint` identifies the primary schema. No selector byte or previous packet is required. The receiver dispatches by fingerprint even if its list order differs. A single-model receiver cannot decode a different predictor.

## Unity API {#unity}

- `ANDCVectorModel`: `Features`, `Rotations`, `InputBytes`, `LatentSize`, `LatentBytes`, `IsLinear`, `Fingerprint`. Latent size counts values; latent bytes exclude corrections and packet overhead.
- `ANDCModel`: use `Joint(i)` and `Reference(i)` for indices below `JointCount`. `PacketSize` is the dedicated buffer size; `BasePacketSize` excludes correction slots. For Compact use the AND2 `VectorModel` and the schema's size instead.
- `ANDCHumanoid`: after a rig change call `Bind()`. Allocate `MaxPacketSize`, call `TryEncode(buffer, out length)` and pass `length` to `TryApply(buffer, length)`. Monitor `LastEncodedBytes` and `RejectedFrames`. [Rig example](poses.md)
