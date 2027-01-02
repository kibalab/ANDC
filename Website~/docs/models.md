# Model selection and file formats

## What comes with ANDC? {#choose-model}

In Unity's Project window, open the ANDC package under **Packages** and expand **Models** (`Packages/com.kibalab.andc/Models`). ANDC 0.4.0 includes seven trained assets. Drag them directly from the package. You do not need Python or a sample import.

| Model | Format | When to use it |
| --- | --- | --- |
| **Extended128** | AND2 | Start here for dance motion. Trained on more clips than Linear128. |
| **Linear128** | AND2 | Compare this baseline with Extended128 on your own clips. |
| **Calibrated128** | AND2 | Try this if hand or foot placement matters. Compare the error and peak packet size with Extended128. |
| **Dance64** | AND1 | Fixed 96-byte pose packets, including 64 latent bytes. Turn **Compact Layout** off. |
| **Lights** | ANDV | 128 normalized light levels that change together in smooth waves. |
| **RepeatedLights** | ANDV | Eight controls repeated in the same order 16 times. Use this for the [128-value example](#connect-vector-model). |
| **Shapes** | ANDV | 64 correlated control envelopes, not a mapping for 51 ARKit channels. |

For [Local Loopback](poses.md#bind-two-rigs), assign the same main pose asset to **Model** on both rigs. All four pose models require Hips and 51 other mapped bones, including Upper Chest, both toes and all finger joints. Eyes and jaw are not required. If a bone is missing, fix the Avatar mapping or [train for your rig](training.md#learn-a-humanoid-pose). The package has no character or animation clips.

`128` is the dedicated AND2 buffer size in bytes, not a Compact packet limit. For a joint angle limit, enable **Compact Layout** and **Bounded Error** on both ends. Compare the three models in [Profile Analyzer](training.md#compare-pose-models) on your clips before setting a byte limit. [Dance validation results](https://github.com/kibalab/ANDC/blob/v0.4.0/Validation~/Hybrid.md)

The three numeric models were trained on synthetic values in [0, 1]. A matching channel count alone does not imply useful compression. [Data Loopback](quickstart.md#data-loopback) works without any model.

## Which file do I need? {#model-formats}

`AND1`, `AND2` and `ANDV` are the first four bytes of a `.andc` file, not presets or packet versions. The [0.4.0 importer](https://github.com/kibalab/ANDC/blob/v0.4.0/Packages/com.kibalab.andc/Editor/ModelImporter.cs) does not accept `AND3`. An `ANDP` recording is training input, not a model.

| Input | File | Where to assign it |
| --- | --- | --- |
| Humanoid with mapped bones | Adaptive `AND2` | Assign the main `ANDCModel` to **Model** on `ANDCHumanoid`. Supports the dedicated codec and both Compact layouts. |
| Existing fixed-size pose stream | `AND1` | Use the same **Model** field with **Compact Layout** off. There is no vector subasset. |
| Float, Vector2 or Vector3 arrays | Numeric `ANDV` | Assign the `ANDCVectorModel` to **Vector Model** on the array field. Match the training columns and their order. |
| An ordered array of joint rotations | [Rotation `ANDV`](training.md#learn-a-vector-block) (`--rotations`) or the `AND2` vector subasset | Assign to **Vector Model** on a `QuaternionArray`. Keep the training order. An `ANDV` file has no bone IDs. |

Import a custom `.andc` file into `Assets`. In separate projects, distribute identical copies. In **Local Loopback**, drag the **same asset** to both components.

Expand `Performer.andc` from the [pose example](training.md#learn-a-humanoid-pose) in the Project window. For `ANDCHumanoid` select **Performer** and check **Format**, **Model ID** and **Joints**. Choose **Performer Vector** only for the joint array. For a standalone `ANDV`, `ANDCVectorModel.Rotations` distinguishes rotations (`true`) from numeric channels (`false`).

## Connect a numeric model {#connect-vector-model}

Create a profile via **Assets > Create > ANDC > Data Profile**. Use the bundled `RepeatedLights.andc` for this example.

1. Set **Decoder Target** to `Gpu` or `Cpu` and leave **Compact Layout** off. The default `Portable` target hides **Vector Model** and ignores assigned models.
2. Expand the first entry under **Fields**. Set **Type** to **Float 32 Array**, **Max Elements** to 128 and **Compression** to **Error Bounded**.
3. Set **Minimum** to 0, **Maximum** to 1 and **Max Error / Component** to 0.002. Drag **RepeatedLights** to **Vector Model**. Check that **Schema ID** changes. This test needs only one profile. When connecting a receiver, compare its ID with the sender’s.

Use [`profile.CreateSchema()`](schema.md#define-the-shared-contract) instead of building the field in C#. Match **Decoder Target** as well as the model and field settings: `Cpu` and `Gpu` yield different schema IDs.

### Did the encoder use the model? {#check-prediction}

Save this as `CheckLevels.cs`, attach it to a GameObject and drag the profile above into **Profile**. Press Play. This measures one block of 128 values in field 0.

```csharp
using K13A.ANDC;
using UnityEngine;

public sealed class CheckLevels : MonoBehaviour
{
    public ANDCProfile profile;

    void Start()
    {
        var schema = profile.CreateSchema();
        var frame = new ANDCFrame(schema);
        var stats = new ANDCAnalyzer(schema);
        var levels = new float[128];
        for (int i = 0; i < levels.Length; i++)
            levels[i] = (i % 8) / 7f;

        if (!frame.TrySetArray(0, levels) || !stats.Measure(frame))
        {
            Debug.LogError("Check the first field and its capacity.");
            return;
        }

        Debug.Log($"Neural blocks: {stats[0].Blocks(BlockMode.Neural)}");
    }
}
```

With `RepeatedLights.andc` expect `Neural blocks: 1`. Stop Play Mode, clear **Vector Model** and run again: expect `Neural blocks: 0`. Zero does not mean the packet failed. Arrays shorter than 128 skip prediction, and a full array can [use a smaller encoding](compression.md).

## Prediction {#prediction}

A `.andc` file contains shared parameters. Training uses many samples, but prediction needs only the current input. The Player needs neither Python nor a history of samples.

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
