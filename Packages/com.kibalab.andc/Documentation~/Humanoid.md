# Humanoid models and pose packets

For general data compression, start with [ANDC](Data.md).
To use an AND2 model with [Compact](Data.md#compact-layout),
enable **Compact Layout** on both ANDCHumanoid components and pass the exact
length from `TryEncode(buffer, out int written)` to `TryApply(buffer, written)`.
Leave it off for legacy packets. AND1 models cannot use Compact.
For a checked angular limit, also enable [Bounded Error](Data.md#bounded-compact)
on both ends. Allocate for the fallback size and always check the return value.
This page covers model training and the dedicated AND1 and AND2 Humanoid codecs.

ANDC compresses the local rotations of a Humanoid rig with a learned, quantized
autoencoder. Hips position and rotation travel separately from the learned
representation. Every packet decodes on its own, including the first packet
after a drop. The model is shared in advance and is not sent with each pose.

## Install

Use Unity 2022.3 and Package Manager > Add package from disk. Select
`Packages/com.kibalab.andc/package.json`. Python is only needed to train models.
For Local Loopback, assign the same `Models/Extended128.andc` main asset to
both components. All four bundled pose models need Hips and 51 other mapped
bones (including Upper Chest, toes and all finger joints; no eyes or jaw).
If the rig has fewer bones, train on its own mapping. No character, motion
clips or transport are included.

Both Humanoid and vector models use `.andc`. The importer reads the first
four ASCII bytes: `AND1` or `AND2` creates an `ANDCModel`; `ANDV` creates an
`ANDCVectorModel`. Training captures use `.andcposes` (`ANDP`), not `.andc`.
Install matching models at both ends before exchanging packets.

## Train a model

1. Use a Humanoid rig with an Animator on its root and accessible bone transforms.
   Use the same rig, local axes, hierarchy and proportions at both ends. Disable
   Optimize Game Objects if it hides the bones. No runtime retargeting is done.
2. Open **ANDC > Export Training Poses**. Assign the rig and a representative
   set of Humanoid clips, then export `train.andcposes` outside Assets. Export a
   different clip with the same rig to `test.andcposes`. Include all the kinds of
   poses you intend to transmit. Only local rotations of mapped non-Hips bones
   are learned. Root object motion, scale and blend shapes are not included.
3. In a separate Python environment with NumPy and PyTorch, run the following
   from the repository root. The trainer is in the package's `Tools~` directory.
   Tested with Python 3.10, NumPy 1.26.4 and PyTorch 2.11.0 on CPU.

```sh
python Packages/com.kibalab.andc/Tools~/train.py train.andcposes Performer.andc --test test.andcposes --packet-bytes 96 --corrections 1
```

4. Check the mean, P95 and maximum joint angle errors in degrees. The moving
   group counts joints with a projected component standard deviation over 0.01.
   These are local rotation errors, not hand/foot contact errors. Evaluate the
   rendered result, especially poses unlike the training set. For AND2 models
   with corrections, compare the base and corrected errors and estimated bytes
   at the default threshold. The training tool uses floating-point estimates;
   measure the final packets in Unity.
   CPU is the default; CUDA is optional via `--device cuda`.
   For ANDC Compact, also try [`--linear`](Data.md#linear-rotation-models)
   with a separate output file. This fits a motion basis on CPU, without gradient steps.
5. Import the same `.andc` file into both Unity projects under Assets.
   The importer builds the CPU model and a GPU decoder texture. Matching bone
   names alone do not make two different trained files compatible.

## Lower pose error with calibration

For AND2, add distinct motion captures with `--extra-poses` (repeatable).
Include independent movements of fingers, hands and the spine. Reserve
separate clips for evaluation. All captures must use the same joint order.

```powershell
python Packages/com.kibalab.andc/Tools~/train.py train.andcposes Calibrated128.andc --extra-poses additional.andcposes --test test.andcposes --packet-bytes 128 --corrections 1 --linear --calibrate
```

`--calibrate` is optional. It uses 180 CPU optimization steps by default
(override with `--steps`) and folds the learned transform into the existing
linear encoder and decoder. There is no new network layer or packet type.
Run this option on representative data: a narrow training set can increase
the number of corrections for unfamiliar poses.

Install the same newly trained model at both ends. Enable **Compact Layout**
and **Bounded Error**, set **Max Error (degrees)** to 0.20 on both ends, and choose
**Standard** on the sender for a quality-oriented starting point. Re-export
GPU layouts after changing the model or bound. Use **Adaptive** if reducing
mean packet size matters more. Compare both on your own motion. The training
command's legacy packet estimate is not the Compact/2 wire size. Allocate
`MaxPacketSize` and send only the returned length.

For a strict 128 B limit, try **FitBudget** with **Packet Limit** set
to 128 and **Max Error (degrees)** set to 0.25. This works with existing linear
models. To compare an optional budget-aware fit on your own clips, train
with `--linear --packet-bytes 128 --corrections 1 --budget-angle 0.25`
instead of `--calibrate`. The optimizer estimates the cost of corrections;
only encoding and decoding actual packets validates the result. Changing
the model requires distributing it and re-exporting GPU layouts. Changing
the sender's search strategy alone does not.

## Choose a packet budget

The default AND2 profile allows 96 bytes, including the Hips transform and
one optional 4-byte joint correction. Each pose is independent. Start here,
then compare your own held-out motion with the following settings:

| Priority | Training arguments |
| --- | --- |
| Fewer bytes | `--packet-bytes 80 --corrections 1` |
| Lower sender cost or lower mean error | `--packet-bytes 96 --corrections 0` |
| Higher fidelity | `--packet-bytes 128 --corrections 1` |

Use a multiple of 4 from 36 to 264 bytes, at least 36 plus 4 per slot.
Choose 0 to 8 slots, not exceeding the number of modeled joints. The trainer
may use fewer bytes than requested on a small rig or low-rank motion.
Check the imported model's packet size. These limits exclude transport overhead.

With slots enabled, the sender reconstructs the quantized pose and corrects
the largest local angular errors above **Correction Threshold Degrees**
(default 1.5). The threshold is not an error guarantee. A higher threshold
can save bandwidth; 180 skips the extra reconstruction. Reserving more slots
takes bits away from every base pose, even when no corrections are sent.
Retrain with zero slots to spend the entire budget on the base pose.

To train an AND1 model, use `--latent 64` instead of both AND2 options. K must be
a multiple of 4 in [4, 128] and less than three times the non-Hips joint count.
Update both ends before switching models.

## Try a local loopback

Import **Local Loopback** in Package Manager > ANDC > Samples. Add
`ANDCHumanoid` to the Animator root of two copies of the rig and assign the
same model. Animate the sender, keep the receiver's Animator free of competing
animation, and offset the receiver GameObject so both are visible. Assign both
to `ANDCLoopback` on an active object and enter Play Mode. Capture and apply
after animation, as in the sample's LateUpdate.

## CPU API

```csharp
byte[] packet = new byte[sender.MaxPacketSize];
if (sender.TryEncode(packet, out int length))
    receiver.TryApply(packet, length);
```

Allocate once and reuse the array. Recheck `sender.MaxPacketSize` after changing
the model or layout. Zero means the model or compression settings are invalid.
Send only the first `length` bytes. Compact packets require the explicit length
on both calls; the one-argument overloads return false in this mode.
Only with Compact Layout **off** can you use `TryEncode(packet)` and
`TryApply(packet)` for fixed-size transport; unused correction slots are zeroed.
For asynchronous transport, copy or hand off ownership before encoding again.
A disabled component or invalid packet returns false without applying a partial
pose. Call Bind() again after editing the bone hierarchy in place.
For custom capture, construct one `ANDCCodec(model)` per stream. Its
`TryEncode` and `TryDecode` use arrays of `model.JointCount` local rotations
ordered by `model.Joint(i)`. The codec reuses scratch buffers; do not share
it between concurrent calls. Use `TryEncode(position, rotation, joints, packet,
out int length)` and `TryDecode(packet, length, joints, out position, out rotation)`
for compact transport. The codec property is `CorrectionThresholdDegrees`.

## GPU API

Use a material with shader `ANDC/Decode Pose`. Assign `model.DecoderTexture`
to `_ANDCWeights`. Upload the packet bytes in order to a one-row linear
RGBA32 Texture2D of width `length / 4`, with no mipmaps. To reuse a texture of
width `model.PacketSize / 4`, zero any unused trailing bytes before upload.
Blit to a linear ARGBFloat target of size `(model.JointCount + 2) x 1`.

- Pixel 0: Hips local position xyz and a valid-root flag in w.
- Pixel 1: Hips local rotation xyzw.
- Pixel 2+i: local rotation xyzw for `model.Joint(i)`.
- A rejected header/root yields zeros. A reserved latent byte yields zero
  joint quaternions. Do not apply a zero quaternion.

For a custom shader, include
`Packages/com.kibalab.andc/Shaders/ANDC.cginc`. Check `ANDCMatches(byteCount)`
before `ANDCReadRoot(position, rotation)` and
`ANDCReadJoint(index, boneId, rotation)`. All return bool. To source bytes
from another GPU buffer, define `ANDC_LOAD4(i)` before including the file.
Return four consecutive bytes at byte offset 4*i as a float4 in [0,255].
The shader produces local pose data, not skinned vertices. It does not write
Unity Transforms. Avoid evaluating the decoder once per mesh vertex.

## Format and limits

All multibyte fields are little-endian. Both versions start with 32 bytes.

| Offset | Bytes | Value |
| --- | ---: | --- |
| 0 | 2 | ASCII AN |
| 2 | 1 | Version 1 or 2 |
| 3 | 1 | AND1: latent width K. AND2: transmitted correction count C |
| 4 | 8 | First eight SHA-256 bytes of the exact model file |
| 12 | 12 | Hips local position, float32 xyz |
| 24 | 8 | Hips local rotation, signed int16 xyzw divided by 32767 |

**AND1:** append K quantized tanh activations: (byte - 128) / 127;
zero byte reserved.

**AND2:** K and the bit widths come from the shared model, not the packet.

1. At offset 32, read ceil(K/16) unsigned exponent bytes. Each block of up to
   16 values uses step `2^((exponent - 192)/8)`; zero is reserved.
2. Read K unsigned codes, packed consecutively least-significant bit first.
   Each group of four uses the same width b (2 to 12). Recover each value as
   `z = (code - (2^b - 1)/2) * step`. Round the end up to a 4-byte boundary.
   This offset is `model.BasePacketSize`.
3. Append C records of four bytes each. The first byte contains the model
   joint index in bits 0..5 and a range selector in bits 6..7. Ranges are
   1/64, 1/8, 1/2 and 4. The next three bytes encode projected local rotation
   xyz as `(byte - 128) * range / 127` (zero byte reserved). Invert the
   projection and post-multiply the base rotation. Each joint occurs at most
   once. The compact length is `BasePacketSize + 4*C`. The only other valid
   length is `PacketSize = BasePacketSize + 4*MaxCorrections` with a zero tail.

The fingerprint detects model mismatches, not packet corruption. Provide
integrity, ordering, rate control and scene-specific position bounds in the
transport. The codec neither queues frames nor interpolates them.

The training file starts with ASCII ANDP, uint32 N and N ascending non-Hips
HumanBodyBones IDs (uint8), then N local xyzw float32 quaternions per frame.
Models start with ASCII AND1 or AND2, uint32 N, uint32 K and N byte IDs.
Only AND2 inserts one uint8 maximum correction count and K/4 uint8 bit widths
here. Both then store N reference xyzw float32 quaternions.
Remaining float32 values are bias-first row-major
encoder K x (1+3N) and decoder 3N x (1+2K) matrices.

The reference is the dominant eigenvector of each joint's quaternion scatter
matrix. For relative rotation (v,w) with w >= 0 the input is 4v/(1+w).
By default both encoders use a learned affine map with quantization-aware training.
AND1 uses tanh. AND2 allocates bits from training variance and selects a
scale per block on every pose. Both decoders project z and z squared and
reverse the rotation mapping.
With `--linear`, AND2 keeps that same matrix layout but stores exact zeros in
the squared columns. ANDC detects those zeros and skips the second projection.
Rotations approaching a half turn from the reference can cross a discontinuity.
The result is lossy and does not enforce bone contacts or joint constraints.
