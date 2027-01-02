# ANDC: compressing data

Install `Packages/com.kibalab.andc/package.json` from disk in Unity 2022.3.
Choose **Data Loopback** in the package's Samples tab. Attach
`ANDCDataLoopback` to an empty GameObject. Assign different source and
destination transforms in matching parent spaces, enter Play Mode, and move
the source. Change the control values and byte budget. **Measure Next 300
Frames** runs a second encode/decode for diagnostics and logs the results.
Turn measurement off when timing your application.

## Designing a profile

Use **Create > ANDC > Data Profile** or construct a schema in C#. Give fields
unique, stable keys. Order matters. Share the same profile and vector models
on both sides. A different schema ID rejects the packet; no field names or
model weights are sent. Re-export shader layouts when the ID changes.
Re-export existing standard layouts once to enable the same precision-cap
check as the CPU decoder. Older textures remain readable but do not store
the minimum permitted cap. This does not change the packet or schema ID.

| Target | Available readers | Compression choices |
| --- | --- | --- |
| Portable | Unity C#, HLSL | Raw, constant, bit packing, integer range, up to 16 palette entries |
| Gpu | Unity C#, HLSL | Portable plus sparse and optional neural blocks |
| Cpu | Unity C# | All of the above plus runs, integer deltas and LZ4 blocks |

Choose a policy per field:

- **Lossless** is the default. It preserves exact bytes, including float bit patterns. Use it for IDs, flags, strings, counters, triggers, and already packed data.
- **ErrorBounded** uses the specified maximum absolute component error for floats and vectors, or degrees per rotation for quaternions. Set a realistic range for non-rotation fields. A value outside the range, an invalid rotation, or an unachievable precision falls back to exact representation. Fixed scalars share a raw fallback flag. Variable blocks can fall back independently. Quaternion sign is not significant for angular error.
- **FixedBudget** lets the encoder reduce bits per component, starting at the configured precision, down to two. Only floating-point types support lossy policies. A shared precision cap affects only budgeted fields; if even the smallest valid encoding cannot fit, encoding fails without changing the destination. No fields are silently dropped. Budgeted fields have no additional error guarantee.

Bounds are checked against the Unity encoder's reconstruction. GPU and VM
floating-point operations can differ in the final bits. Leave a margin for
platform differences. Use Lossless when bit equality matters.

A profile has 1 to 256 fields. Capacity means elements for numeric arrays,
bytes for strings, raw bytes and string arrays (including lengths). The
worst-case buffer must fit 65,535 bytes. Transports can impose much smaller
limits. A single bool costs 21 bytes as a packet: group small values together.
Random bytes cannot be guaranteed to shrink. A raw variable block still costs
five bytes beyond its data, plus shared packet overhead.

## C# API

Reference `K13A.ANDC` and import `K13A.ANDC`. Construct once per stream:

```csharp
var schema = new ANDCSchema(DecoderTarget.Gpu,
    new ANDCField("scene", FieldType.Int32),
    new ANDCField("cue", FieldType.UTF8String, 128),
    new ANDCField("weights", FieldType.Float32Array, 64)
        { policy = CompressionPolicy.ErrorBounded, tolerance = 0.002f });
var stream = new ANDCStream(schema);
var send = new ANDCFrame(schema);
var receive = new ANDCFrame(schema);
var buffer = new byte[schema.MaxPacketSize];
```

Or use `profile.CreateSchema()`. Reuse that schema **instance** for a stream
and its local frames. Separate endpoints use equivalent schemas. For each update:

```csharp
if (send.TrySet(0, 42) && send.TrySetString(1, "Go") &&
    send.TrySetArray(2, weights) &&
    stream.TryEncode(send, buffer, 0, Math.Min(256, buffer.Length), out int n))
{
    if (stream.TryDecode(buffer, n, receive) &&
        receive.TryGet(0, out int scene) &&
        receive.TryGetArray<float>(2, out var levels))
        Apply(scene, receive.GetString(1), levels);
}
```

Here `weights` is a float array with values in [0,1]; `Apply` is your callback.
Use `System.Math` for `Math.Min`. Transmit exactly `n` bytes. For asynchronous
transports retain a buffer until the send completes. Streams own scratch space:
do not use one instance concurrently. Decode failures leave the last accepted
frame unchanged. Frames need no prior packet; the transport decides how to
handle loss, duplicates and ordering.

Use `Clear()` or `Remove(index)` for absence. A present empty array or string is
different. A failed setter does not erase its previous value. `Has(index)`,
`Bytes(index)`, `TrySetBytes`, `TrySetStrings`, `GetStrings` and
`schema.IndexOf(key)` cover dynamic access. Cache indices. Spans are views;
consume them before changing the frame or decoding again. String getters
allocate strings. For a hot path consume UTF-8 through `Bytes` instead.

Use a separate `ANDCAnalyzer(schema)`. Call `Measure(source, budget)` on
representative frames, then inspect `ToString()` or `analyzer[index]`.
The analyzer actually encodes and decodes. Min/max savings exclude zero-source
frames. Overall savings is one minus total packet bytes divided by total
present value bytes. Per-field bits include each present variable's directory
entry and block prefix but not shared overhead, padding or absent field slots.
Violations count differing lossless fields or out-of-bound numeric samples,
not dropped transport frames. Times exclude analysis and transport.

## Optional vector models

Install PyTorch and NumPy only on the training machine. From the repository root:

```powershell
python Packages/com.kibalab.andc/Tools~/train_vectors.py train.csv Assets/Levels.andc --test validation.csv --bytes 32 --tolerance 0.002
```

Use different training and validation captures. Supply one row per sample,
without a header, as CSV or a 2-D NumPy file. Use 4 to 1024 finite scalar
components. With `--rotations`, supply 2 to 256 unit xyzw quaternions per
CSV or NumPy row (8 to 1024 columns), or two matching `.andcposes` captures
with at least two joints. Each rotation projects to three components and
the first latent group needs four. For a single rotation, use an untrained
`Quaternion` field instead. Tolerance is in degrees for rotations. Choose a latent
budget in multiples of four bytes and compare final packets, not just latent
size. The trainer's estimates are before fallback and packet overhead.

Import the resulting `.andc` vector model (`ANDV`) and assign it to an ErrorBounded float, Vector2,
Vector3 or quaternion array in a Cpu or Gpu profile. The complete component
count and order must match. A partial array uses ordinary compression. Neural
mode is tried only when smaller than the current candidate. Large prediction
errors are corrected individually or the entire block falls back. Tolerance
in the profile, not the training command, controls the encoder.

## Multiple predictors {#model-selection}

Use `WithAlternatives` on a single Compact/2 schema. Add one to three different predictors of the same shape and meaning. Verify channel and joint order yourself. Both endpoints need all candidates. Recreate GPU layouts and use the matching shader include.

```csharp
var schema = ANDCSchema.BoundedPose(primary.VectorModel, .25f)
    .WithAlternatives(second.VectorModel, third.VectorModel);
var tx = new ANDCStream(schema) { SelectionInterval = 30 };
var rx = new ANDCStream(schema);
var input = new ANDCFrame(schema);
var output = new ANDCFrame(schema);
var layout = ANDCShaderLayout.Create(schema);
```

The default interval of 1 chooses the smallest successful encoding within the byte budget. Ties favor the first candidate. With a longer interval the sender reuses the winner, immediately searching again if it does not fit. This can save CPU but raise the peak size. Set the actual limit in `TryEncode`, not just the interval. The primary model determines the initial `QuantizeCorrections` setting for all candidates.

`LastCandidate` is the zero-based local index after success. `schema.Candidate(i).Fingerprint` identifies the packet; `schema.Fingerprint` identifies the primary. No selector byte or previous packet is required. The receiver dispatches by fingerprint even if its list order differs. A single-model receiver cannot decode a different predictor.

## Compact layout

Use **Compact Layout** on Cpu or Gpu when every frame has the same fields
and the transport already gives the exact byte count. Both endpoints must opt
in. The standard layout remains the default for optional values, arbitrary
arrays, strings and raw bytes. Use Bounded Compact for full model arrays with an error limit.
Packets do not reference a previous frame. Preserve the returned length; a
padded buffer is not a packet.

For Humanoid motion, assign the same adaptive `.andc` to both
`ANDCHumanoid` components and enable **Compact Layout**. Match the correction
threshold. The importer exposes the original weights as a vector subasset;
the model file and bone order do not change. Use `CompactSchema` for the
shader layout and allocate `sender.MaxPacketSize` bytes. Both are available
before binding the rig. Pass the exact length from `TryEncode(packet, out int written)`
to `TryApply(packet, written)`; the single-argument calls are for legacy packets only.
For direct access:

```csharp
var schema = ANDCSchema.CompactPose(model.VectorModel, model.MaxCorrections);
var sender = new ANDCStream(schema);
var receiver = new ANDCStream(schema);
var send = new ANDCFrame(schema);
var received = new ANDCFrame(schema);
var buffer = new byte[schema.MaxPacketSize];

if (send.TrySet(0, hips.localPosition) && send.TrySet(1, hips.localRotation) &&
    send.TrySetArray(2, rotations) && sender.TryEncode(send, buffer, out int length) &&
    receiver.TryDecode(buffer, length, received) &&
    received.TryGetArray<Quaternion>(2, out var joints))
    joints.CopyTo(destinationRotations);
```

`model` is an `ANDCModel`. Both rotation arrays use `model.Joint(i)` order
without Hips. The Gpu preset fields are `hips` (lossless Vector3), `rotation`
(Quaternion, FixedBudget, 18 bits per retained component), and `joints`
(QuaternionArray, FixedBudget, full non-Hips count, vector subasset).
The last field also accepts an `ANDV` rotation model if both ends use that model.

For other layouts, use `ANDCSchema.Compact(target, maxCorrections, fields)`.
Use fixed scalars, optionally followed by **one** full-length FixedBudget
float, Vector2, Vector3 or quaternion array with its own vector model.
The model fixes the array precision. Choose zero correction slots except
for rotation models with at most 64 joints, where 0..8 slots are allowed
(no more than the joint count). Scalar precisions do not shrink to fit.
Missing fields, short arrays, unrepresentable quantized scalars or an
insufficient budget fail the encode rather than dropping data.

**Correction Threshold** (1.5 degrees in the pose preset) triggers a
limited number of corrections; it is **not** a maximum allowed error.
For quadratic rotation models the encoder tries the original scale and a
lower quantization-error alternative per group. It reconstructs both candidate
poses after corrections and only switches if the sum and peak of joint
angular errors and the slot count do not increase. This costs extra
sender CPU time and does not bound hand or foot position. See the
[full-pose comparison](https://github.com/kibalab/ANDC/blob/v0.3.0/Validation~/ANDC.md#full-pose-comparison).

## Linear rotation models

For a real-time Humanoid stream, start by comparing 128-byte models on
your own clips. Use the [capture procedure](Humanoid.md#train-a-model) and save to a
new file. The packet budget includes the optional correction.

```powershell
python Packages/com.kibalab.andc/Tools~/train.py train.andcposes Linear128.andc --test test.andcposes --packet-bytes 128 --corrections 1 --linear
```

1. Import the same file at both endpoints. Check **Decoder: Linear** on
   the model. The AND2 label is the model container, not the wire format.
2. Enable **Compact Layout** on both Humanoid components. For a GPU reader,
   export the ANDC layout again from the matching profile. The fingerprint
   changes with the weights. A previously exported layout for an unchanged
   model remains readable; re-export to enable the linear shader shortcut.
3. Check angular error and hand/foot positions on other clips. Compare the
   [measured costs](https://github.com/kibalab/ANDC/blob/v0.3.0/Validation~/ANDC.md#linear-motion) with your
   actual budget. Compact/1 limits correction count, not angular error.
   Choose [Bounded Compact](#bounded-compact) to check each joint instead.

For a rotation array without the Humanoid component, use
`train_vectors.py --rotations --linear` with the normal input, output,
validation, tolerance and byte arguments. This option does not apply to
general float arrays or the AND1 trainer. By default both linear trainers
fit the projection on CPU without gradient steps. Training estimates do
not include Compact scale search.

The basis is fitted to centered joint coordinates, giving poses farther
from the mean more weight. The encoder and decoder share inverse gains
to balance quantization across the axes. The Compact encoder weights each
coefficient's squared quantization error by its decoder column's squared
length. For this orthogonal basis that estimates error in projected space,
not joint angle or world position. It reconstructs once to choose corrections,
or not at all when no corrections are allowed. The packet layout is unchanged.

The C# runtime caches packed weights once per model and direction, not per
frame. This trades extra managed memory for lower CPU cost. The shader
reads decoder weights from the exported layout texture.

### Calibrated linear rotations

Add `--calibrate` to either linear trainer to optimize gains and directions
within each quantization block. This uses 180 CPU steps by default;
`--steps` overrides that count. In the pose trainer, `--extra-poses` can
add more motion captures. Do not reuse these captures as evaluation data.
See [the calibration example](Humanoid.md#lower-pose-error-with-calibration).
Calibration changes the model fingerprint, not the decoder implementation.

## Shader access

Export the layout in the profile inspector, or bind the result of
`ANDCShaderLayout.Create(schema)` to `_ANDCSchema`. Destroy runtime textures
when done. For an independent stream, upload little-endian packet bytes
to a single-row linear RGBA32 texture, point filtering, no mipmaps, padded
to complete pixels. Bind it to `_ANDCPacket`. Respect the device's texture
width. In shader model 4.0 or later:

```hlsl
#include "Packages/com.kibalab.andc/Shaders/ANDCData.cginc"
ANDCView v;
ANDCFieldView field;
float4 value;
if (!ANDCTryOpen(uint2(0, 0), byteCount, v)) return 0;
if (!ANDCTryField(v, 2, field)) return 0;
if (!ANDCTryRead(field, elementIndex, value)) return 0;
return value;
```

Use the actual unpadded byte count. For the sample **ANDC/Read Field**
shader set `_PacketBytes` to that length for Compact, or zero for standard
packets. Standard packets store the length at byte offset 12.
`ANDCTryReadBits` returns uint4 lanes;
prefer it for exact int32, raw bits or UTF-8 bytes. Strings expose bytes,
not glyphs. Opening verifies header and layout, **not** integrity. Verify
`ANDCCheckCrc(v)` in a separate validation pass once per packet or validate
before upload. Do not repeat a full CRC per vertex. The sample shader uses
`_Field = -1` for checking the CRC. CRC detects corruption, not forgery.

## Standard ANDC packet format

All multi-byte values are little endian; bit streams are LSB first. Independent
of AND1 and AND2. No version negotiation.

| Offset | Bytes | Content |
| --- | ---: | --- |
| 0 | 4 | ASCII ANDC |
| 4 | 8 | First eight SHA-256 bytes of the canonical schema definition in ANDCSchema |
| 12 | 2 | Total packet bytes, including CRC |
| 14 | 1 | Bit 7 presence mask; bit 6 raw fixed scalars; bits 0..5 precision cap (2..24) |
| 15 | 1 | Field count minus one |
| 16 | optional | Presence bits in schema order, rounded up to bytes; otherwise all present |
| next | variable | Fixed scalar slots, then padding to the next byte |
| next | 2 per variable | Absolute exclusive block end, from packet start; absent blocks take zero bytes |
| next | variable | Present variable blocks in field order |
| end - 4 | 4 | IEEE CRC32 of all preceding bytes |

Type IDs: 1 bool, 2 int32, 3 float32, 4 Vector2, 5 Vector3, 6 quaternion,
7 UTF-8, 8 raw bytes, 9..15 arrays of types 1..7. A raw bool is one byte
(0/1). Float lanes use IEEE binary32 in xyzw order. A string array starts
with a uint16 count, then repeated uint16 byte length and UTF-8 bytes.
Other arrays are contiguous values. Missing fixed slots still occupy bits.
Fixed bools take one bit, even under raw fallback. Integers use 32 bits.
A quantized vector uses one uniform code per component; rotations use
the index of the largest absolute component (2 bits), then three codes
over [-1/sqrt(2),1/sqrt(2)], normalizing sign so the omitted lane is positive.

Each present variable block starts with mode (one byte) and original byte
length (uint16). Remaining bytes depend on mode:

| ID | Body |
| --- | --- |
| 0 | Original bytes |
| 1 | One repeated element |
| 2 | Bit stream using field precision |
| 3 | Width byte, int32 minimum, packed unsigned offsets |
| 4 | Count byte (2..16), palette entries, packed indices |
| 5 | Ascending uint16 index and nonzero element pairs |
| 6 | uint16 run length and element pairs |
| 7 | Width byte, first int32, packed ZigZag differences |
| 8 | LZ4 block without size prefix |
| 9 | Model-sized adaptive latent (scale bytes and mixed-width groups), then sorted corrections |

A correction consists of a uint16 component index and raw float, or a uint16
joint index and one byte-aligned rotation at the profile precision (raw xyzw
for 32-bit precision). The profile fixes the width; the block end gives the
number of corrections. Neural data requires the exact model fingerprint.

## Compact wire format

The schema selects the format out of band. Compact uses the same byte and
bit order but no magic, length, mask or field directory. Do not sniff it.

| Offset | Bytes | Content |
| --- | ---: | --- |
| 0 | 8 | Schema fingerprint, domain-separated by `ANDC/compact/1` and slot count |
| 8 | F | Required fixed fields at configured widths, padded to a byte |
| 8 + F | L - S | Optional neural latent, including scales |
| next | 4 per correction | Optional rotation residuals, highest error first |
| end - 4 | 4 | IEEE CRC32 of all preceding bytes |

For the pose preset, F = 19: Hips position at 8..19 and smallest-three
rotation at 20..26. The latent begins at 27. L is the model's aligned
latent size including G = ceil(latent dimensions / 16) exponent bytes.
Let B be total length minus 12 and F. With a model, S = (L - B) mod 4
in 0..3. Then (B + S - L) / 4 is the number of corrections. Without a
model, B must be zero.

S = 0 keeps G exponents. Otherwise store the minimum exponent in one byte,
then G unsigned deltas at floor(8 × (G - S - 1) / G) bits each, padded to
G - S bytes including the minimum. Choose the largest S that fits, capped
at G - 2 and 3. Other latent bytes are unchanged. Each group uses step
2^((exponent - 192)/8), with up to 16 values, widths shared by four lanes.
A correction contains a 6-bit joint index and 2-bit band, then three bytes
representing signed coordinates biased by 128. Multiply each unbiased
coordinate by the band's range (1/64, 1/8, 1/2 or 4) divided by 127.
For v = coordinates / 4 the correction quaternion is
`(2v, 1 - dot(v,v)) / (1 + dot(v,v))`. Post-multiply the predicted rotation.

## Bounded Compact

Enable **Compact Layout** and **Bounded Error** at both ends. Match the
model, field order and angular tolerance. Use the component's `MaxPacketSize`,
not `Model.PacketSize`: a raw fallback can exceed the model's legacy packet
limit. A smaller explicit byte budget may reject a frame. Skip it and keep
sending subsequent frames. For GPU access, export the matching Gpu schema again.
Neither the model file nor older packets change. A v1 receiver cannot
read v2. Hips position is lossless, Hips rotation uses at least 18 bits
per stored component, and the final array contains at most 64 rotations.
A joint bound is not a bound on end-effector position.

When a wide correction cannot meet the angular bound, the encoder can
store just that joint's absolute local rotation. Other joints still use
the prediction and any needed corrections. This is automatic and does
not require retraining. If the result exceeds the budget or the size of
the packed array, or the absolute quantization fails, the encoder can
still try another profile or the existing whole-array fallbacks.

Update CPU receivers and rebuild receiving shaders **before** updating
the sender. Earlier Compact/2 readers reject packets with bit 7 set.
New readers also accept older packets. The schema fingerprint is unchanged.

```csharp
var schema = ANDCSchema.BoundedPose(model.VectorModel, .25f);
var tx = new ANDCStream(schema) { Search = PoseSearch.Adaptive };
var frame = new ANDCFrame(schema);
var packet = new byte[schema.MaxPacketSize];
if (frame.TrySet(0, hips.localPosition) && frame.TrySet(1, hips.localRotation) &&
    frame.TrySetArray(2, rotations) && tx.TryEncode(frame, packet, out int length))
    Send(packet, length);
```

Send only the returned bytes. To apply a hard limit call
`TryEncode(frame, packet, 0, limit, out length)`. On failure length is
zero, the destination is unchanged and the caller must not send stale data.
On the component, zero **Packet Limit** means use the supplied buffer length.
Check **Rejected Frames**. A 51-joint preset may require 857 bytes for
an entire raw frame, not 128. Ordinary timestamps and routing are external.
In the [budget study](https://github.com/kibalab/ANDC/blob/v0.3.0/Validation~/Hybrid.md#hard-packet-limits),
FitBudget with Linear128 accepted 4,740 of 5,920 holdout frames at 128 B
and .25 degrees. Allocate MaxPacketSize for uninterrupted output, including
the transport's separate overhead. Do not pad the transmitted array.

Adaptive chooses a single profile from current latent amplitudes and
decoder weights, starting from Standard for nonlinear models. If even
the shortest possible representation cannot fit, it chooses a narrower
profile before encoding. FitBudget stops at the first fit. If Standard
needs too many corrections on a linear model, it may adjust up to three
quantized coefficients and recheck the resulting packet before moving on.
Smallest minimizes length across the four unadjusted schedules only.
Standard, Compact, Lean and Fine force one schedule, not a hard length or
a quality preset. No profile requires the preceding packet.
The sender decodes the quantized bytes and checks actual angular error,
reserving 0.00025 degrees on neural corrections for numeric differences.
For strict reproducibility use the CPU reader. GPU arithmetic can vary
across devices. Never treat the shader's random access as packet validation:
verify CRC and trust only a validated source.

For numeric arrays choose `ANDCSchema.BoundedCompact(target, fields)`
with a final full tensor and matching ErrorBounded model. Compact/2
requires all fixed fields and exactly one final model. No FixedBudget
fields or optional values. For user-defined structs
use one named field per value, not an in-memory struct dump.

### Error metrics

Cpu and Gpu schemas support ErrorBounded numeric metrics. Component
(default) checks absolute error per float. Relative checks
`abs(decoded - x) <= max(absoluteFloor, tolerance * abs(x))`; zero has
to reconstruct exactly when the floor is zero. Euclidean limits the
length of each Vector2/3 error or the entire Float32Array error. A
conservative per-component allowance uses tolerance / sqrt(N), with N
based on capacity. Relative and Euclidean change the schema ID. Portable
does not support those policies. Rotations use shortest-arc degrees.

Use Float32Array capacity 4 for `TrySetColor` / `TryGetColor` (RGBA,
no color-space conversion), or 16 for `TrySetMatrix` / `TryGetMatrix`
(column-major, Euclidean becomes Frobenius). For a lossless field only,
`TrySetMatrix(index, value, true)` may write 10 floats (position xyz,
rotation xyzw, scale xyz) if reassembly matches bit for bit on the sender.
Otherwise it writes all 16, including shear. Keep this off if consumers
require 16 values or bitwise matrix equality across platforms.

### Compact/2 wire format

Little endian, low bits first, no inter-frame state. Schema domain
`ANDC/compact/2`.

| Offset | Bytes | Content |
| --- | ---: | --- |
| 0 | 8 | Schema fingerprint |
| 8 | 1 | Control |
| 9 | F | Fixed fields in order, byte-padded |
| 9 + F | variable | Final array, full capacity |
| length - 4 | 4 | IEEE CRC32 over all preceding bytes |

For the .25 degree pose preset F = 19 (Hips xyz at 9..20 and rotation at
21..27). Control 16 selects packed values, 20 raw array, 24 raw fixed
fields plus raw array (booleans remain one bit). In the last case F uses
raw widths. For predicted rotations bit 7 selects absolute joints, bit 4 is zero, bits 6..5 are profile,
bit 3 selects mask, bit 2 narrow correction, bits 1..0 scale savings S.
Numeric neural arrays use control 0 and standard neural data followed by
sorted uint16 index + float32 replacement pairs until CRC.

An optional numeric Compact/2 extension uses control 28 (0x1C). Upgrade CPU
readers and GPU shaders before enabling Quantize Corrections on a numeric ANDV
importer or assigning `stream.QuantizeCorrections = true`. The option affects
encoding only, is off by default and does not change the fingerprint. Legacy
readers reject this control. The latent is unchanged. From the latent end to
the CRC, read one or more records of:

| Number of scalar components N | Record |
| --- | --- |
| 1..256 | uint8 index, uint8 value |
| 257..1024 | little-endian uint16 index, uint8 value |

Only use this on a non-rotation model with packed width at most 8 bits.
The index addresses a flattened component in [0,N) and must strictly increase.
Decode the absolute replacement as `minimum + value * ((maximum - minimum) / 255)`.
The encoder checks every replacement against the original tolerance, retaining
the old representation if any component fails. The latent and records must
fit within the packed array size. Partial records are invalid.

Rotation profiles 0..3 are Standard, Compact, Lean, Fine. Standard uses
the original 4-byte-aligned latent size. Compact reduces the last eight
four-lane widths by one; Lean reduces every width by one; Fine increases
every width by one. Clamp widths to [2,12]. Alternate latent sizes round
up to one byte. Apply the same exponent packing as compact/1, removing S
bytes. After the latent, read the optional absolute rotations, then the
remaining correction bytes up to the CRC.

If bit 7 is set, bit 2 must be clear. Read `ceil(joints/8)` mask bytes
in model order (joint 0 in the least significant bit of byte 0). The
mask must be nonempty with no bits outside the array. Read one packed
rotation per set bit in ascending index order, without per-joint padding.
Use the same precision as control 16: 2 index bits and three components
(35 bits total at .25 degrees), or raw xyzw for a 32-bit scalar width.
Zero-pad the last byte. Replace these joints instead of applying a
residual. Neither sparse nor masked corrections may name them. For
50 joints with one exception at .25 degrees this prefix adds 7 + 5 B.

Sparse: strictly ascending 6-bit indices each followed by a 10- or
26-bit token. Mask: ceil(joints/8) bytes, least significant bit first,
then one token per set bit in index order, zero high padding. Narrow
tokens contain three 3-bit axes biased by 3 (7 invalid) and one scale
bit. Multiply signed axes by clamp(tolerance - .00025, 0, 180) times
pi/360, doubled if scale is set. Wide tokens use the compact/1 band and
three signed biased bytes. Apply the compact/1 quaternion formula to
either. No corrections means both correction flags are clear.
