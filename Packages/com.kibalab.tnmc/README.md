# Trans Neural Motion Compression

For general data compression, start with [TNMC3](Documentation~/Data.md).
To use a TNM2 model with [Compact](Documentation~/Data.md#compact-layout),
enable **Compact Layout** on both TNMCHumanoid components and pass the exact
length from `TryEncode(buffer, out int written)` to `TryApply(buffer, written)`.
Leave it off for legacy packets. TNM1 models cannot use Compact.
For a checked angular limit, also enable [Bounded Error](Documentation~/Data.md#bounded-compact)
on both ends. Allocate for the fallback size and always check the return value.
The Data Loopback sample needs no model or SDK. The rest of this page covers
the original, dedicated TNMC1 and TNMC2 Humanoid codecs.

TNMC compresses the local rotations of a Humanoid rig with a learned, quantized
autoencoder. Hips position and rotation travel separately from the learned
representation. Every packet decodes on its own, including the first packet
after a drop. The model is shared in advance and is not sent with each pose.

## Install

Use Unity 2022.3 and Package Manager > Add package from disk. Select
`Packages/com.kibalab.tnmc/package.json`. No Python libraries or SDKs are needed
to run a trained model in Unity. This preview does not include a pretrained
model, Udon behaviour or transport.

## Train a model

1. Use a Humanoid rig with an Animator on its root and accessible bone transforms.
   Use the same rig, local axes, hierarchy and proportions at both ends. Disable
   Optimize Game Objects if it hides the bones. No runtime retargeting is done.
2. Open **TNMC > Export Training Poses**. Assign the rig and a representative
   set of Humanoid clips, then export `train.tnposes` outside Assets. Export a
   different clip with the same rig to `test.tnposes`. Include all the kinds of
   poses you intend to transmit. Only local rotations of mapped non-Hips bones
   are learned. Root object motion, scale and blend shapes are not included.
3. In a separate Python environment with NumPy and PyTorch, run the following
   from the repository root. The trainer is in the package's `Tools~` directory.
   Tested with Python 3.10, NumPy 1.26.4 and PyTorch 2.11.0 on CPU.

```sh
python Packages/com.kibalab.tnmc/Tools~/train.py train.tnposes Performer.tnmc --test test.tnposes --packet-bytes 96 --corrections 1
```

4. Check the mean, P95 and maximum joint angle errors in degrees. The moving
   group counts joints with a projected component standard deviation over 0.01.
   These are local rotation errors, not hand/foot contact errors. Evaluate the
   rendered result, especially poses unlike the training set. For TNM2 models
   with corrections, compare the base and corrected errors and estimated bytes
   at the default threshold. The training tool uses floating-point estimates;
   measure the final packets in Unity.
   CPU is the default; CUDA is optional via `--device cuda`.
   For TNMC3 Compact, also try [`--linear`](Documentation~/Data.md#linear-rotation-models)
   with a separate output file. This fits a motion basis on CPU, without gradient steps.
5. Import the same `.tnmc` file into both Unity projects under Assets.
   The importer builds the CPU model and a GPU decoder texture. Matching bone
   names alone do not make two different trained files compatible.

## Choose a packet budget

The default TNM2 profile allows 96 bytes, including the Hips transform and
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

Existing TNM1 models and packets still work with the same model file. To train
a legacy model, use `--latent 64` instead of both TNM2 options. K must be
a multiple of 4 in [4, 128] and less than three times the non-Hips joint count.
Older decoders cannot read TNM2. Update both ends before switching models.

## Try a local loopback

Import **Local Loopback** in Package Manager > TNMC > Samples. Add
`TNMCHumanoid` to the Animator root of two copies of the rig and assign the
same model. Animate the sender, keep the receiver's Animator free of competing
animation, and offset the receiver GameObject so both are visible. Assign both
to `TNMCLoopback` on an active object and enter Play Mode. Capture and apply
after animation, as in the sample's LateUpdate.

## CPU API

```csharp
byte[] packet = new byte[sender.Model.PacketSize];
if (sender.TryEncode(packet, out int length))
    receiver.TryApply(packet, length);
```

Allocate once and reuse the array. Send only the first `length` bytes for a
compact packet. For fixed-size transport the original `TryEncode(packet)` and
`TryApply(packet)` accept the full buffer; unused correction slots are zeroed.
For asynchronous transport, copy or hand off ownership before encoding again.
A disabled component or invalid packet returns false without applying a partial
pose. Call Bind() again after editing the bone hierarchy in place.
For custom capture, construct one `TNMCCodec(model)` per stream. Its
`TryEncode` and `TryDecode` use arrays of `model.JointCount` local rotations
ordered by `model.Joint(i)`. The codec reuses scratch buffers; do not share
it between concurrent calls. Use `TryEncode(position, rotation, joints, packet,
out int length)` and `TryDecode(packet, length, joints, out position, out rotation)`
for compact transport. The codec property is `CorrectionThresholdDegrees`.

## GPU API

Use a material with shader `TNMC/Decode Pose`. Assign `model.DecoderTexture`
to `_TNMCWeights`. Upload the packet bytes in order to a one-row linear
RGBA32 Texture2D of width `length / 4`, with no mipmaps. To reuse a texture of
width `model.PacketSize / 4`, zero any unused trailing bytes before upload.
Blit to a linear ARGBFloat target of size `(model.JointCount + 2) x 1`.

- Pixel 0: Hips local position xyz and a valid-root flag in w.
- Pixel 1: Hips local rotation xyzw.
- Pixel 2+i: local rotation xyzw for `model.Joint(i)`.
- A rejected header/root yields zeros. A reserved latent byte yields zero
  joint quaternions. Do not apply a zero quaternion.

For a custom shader, include
`Packages/com.kibalab.tnmc/Shaders/TNMC.cginc`. Check `TNMCMatches(byteCount)`
before `TNMCReadRoot(position, rotation)` and
`TNMCReadJoint(index, boneId, rotation)`. All return bool. To source bytes
from another GPU buffer, define `TNMC_LOAD4(i)` before including the file.
Return four consecutive bytes at byte offset 4*i as a float4 in [0,255].
The shader produces local pose data, not skinned vertices. It does not write
Unity Transforms. Avoid evaluating the decoder once per mesh vertex.

## Format and limits

All multibyte fields are little-endian. Both versions start with 32 bytes.

| Offset | Bytes | Value |
| --- | ---: | --- |
| 0 | 2 | ASCII TN |
| 2 | 1 | Version 1 or 2 |
| 3 | 1 | TNM1: latent width K. TNM2: transmitted correction count C |
| 4 | 8 | First eight SHA-256 bytes of the exact model file |
| 12 | 12 | Hips local position, float32 xyz |
| 24 | 8 | Hips local rotation, signed int16 xyzw divided by 32767 |

**TNM1:** append K quantized tanh activations: (byte - 128) / 127;
zero byte reserved.

**TNM2:** K and the bit widths come from the shared model, not the packet.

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

The training file starts with ASCII TNP1, uint32 N and N ascending non-Hips
HumanBodyBones IDs (uint8), then N local xyzw float32 quaternions per frame.
Models start with ASCII TNM1 or TNM2, uint32 N, uint32 K and N byte IDs.
Only TNM2 inserts one uint8 maximum correction count and K/4 uint8 bit widths
here. Both then store N reference xyzw float32 quaternions.
Remaining float32 values are bias-first row-major
encoder K x (1+3N) and decoder 3N x (1+2K) matrices.

The reference is the dominant eigenvector of each joint's quaternion scatter
matrix. For relative rotation (v,w) with w >= 0 the input is 4v/(1+w).
By default both encoders use a learned affine map with quantization-aware training.
TNM1 uses tanh. TNM2 allocates bits from training variance and selects a
scale per block on every pose. Both decoders project z and z squared and
reverse the rotation mapping.
With `--linear`, TNM2 keeps that same matrix layout but stores exact zeros in
the squared columns. TNMC3 detects those zeros and skips the second projection.
Rotations approaching a half turn from the reference can cross a discontinuity.
The result is lossy and does not enforce bone contacts or joint constraints.
