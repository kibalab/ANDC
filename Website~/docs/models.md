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

1. Numeric channels enter in training order. For rotations, use the joint's reference quaternion. Choose the relative quaternion `(v,w)` with `w >= 0` and map it to `4v / (1+w)`. This gives three features per joint. Rotations near 180° from the reference can cross a discontinuity.
2. An affine map produces K latent values. AND2 and ANDV share a bit width (2…12) per four values and a scale per block of up to 16. Widths come from the model; exponents travel with each update. AND1 instead quantizes tanh activations into bytes.
3. The decoder combines `z` and its elementwise square. A linear model stores zeros in the squared columns so the runtime can skip that work. The encoder evaluates the **quantized** reconstruction. The [packet policy](architecture.md#formats) determines whether to add corrections, fall back or reject. Training loss alone is not an error bound.

## Binary layouts {#files}

Little-endian. Magic is four ASCII bytes. J = mapped joints excluding Hips; N = features; K = latent width. Quaternions are four Float32 values in xyzw order.

### ANDP {#andp}

```mermaid
flowchart TD
    Magic["ANDP"] --> Count["J : u32"]
    Count --> Bones["boneId : u8[J]"]
    Bones --> Frames["localRotation : quat[J]"]
    Frames -->|Next frame| Frames
```

### ANDV {#andv}

```mermaid
flowchart TD
    Magic["ANDV"] --> Shape["N, K, rotations : u32"]
    Shape --> Bits["width : u8[K/4]"]
    Bits -->|rotations = 1| Reference["reference : quat[N/3]"]
    Bits -->|rotations = 0| Matrices["Matrices"]
    Reference --> Matrices
```

### AND1 / AND2 {#and1-and2}

```mermaid
flowchart TD
    Magic["AND1 / AND2"] --> Shape["J : u32, K : u32"]
    Shape --> Bones["boneId : u8[J]"]
    Bones -->|AND2| Count["maxCorrections:u8 width:u8[K/4]"]
    Count --> Reference["reference : quat[J]"]
    Bones -->|AND1| Reference
    Reference --> Matrices["Matrices"]
```

`ANDP` is training data, not a model. `ANDV` includes references only when `rotations = 1`. Pose models use `N = 3J`. Matrices are row-major Float32, bias first in each row: encoder `K × (N+1)` then decoder `N × (2K+1)`. Never send these matrices as a [frame](packets.md).

## Unity API {#unity}

- `ANDCVectorModel`: `Features`, `Rotations`, `InputBytes`, `LatentSize`, `LatentBytes`, `IsLinear`, `Fingerprint`. Latent size counts values; latent bytes exclude corrections and packet overhead.
- `ANDCModel`: use `Joint(i)` and `Reference(i)` for indices below `JointCount`. `PacketSize` is the dedicated buffer size; `BasePacketSize` excludes correction slots. For Compact use the AND2 `VectorModel` and the schema's size instead.
- `ANDCHumanoid`: after a rig change call `Bind()`. Allocate `MaxPacketSize`, call `TryEncode(buffer, out length)` and pass `length` to `TryApply(buffer, length)`. Monitor `LastEncodedBytes` and `RejectedFrames`. [Rig example](poses.md)
