# C# API

With `using K13A.ANDC;`, place the example inside a method. Field indices start at zero. Use one schema instance per local stream and its frames. [Runnable writer and reader](streaming.md)

## ANDCField / ANDCProfile {#definition}

```csharp
var field = new ANDCField("dimmers", FieldType.Float32Array, 128)
{
    policy = CompressionPolicy.ErrorBounded,
    minimum = 0f, maximum = 1f, tolerance = 0.002f
};
var schema = new ANDCSchema(DecoderTarget.Portable, field);
```

- `ANDCField(string key, FieldType type, int capacity = 1)` creates a value type. Defaults: `Lossless`, `Component`, range 0…1, tolerance 0.001, `absoluteFloor` 0, `bits` 12, no `model`. Capacity is an element count for typed arrays and a byte limit for text and raw bytes. See [policies and units](schema.md).
- `ANDCProfile.CreateSchema()` builds a new schema from the asset. Cache the result. Inspect the resulting fields because the profile can normalize unsupported combinations or discard an incompatible model.

## ANDCSchema {#schema}

`new ANDCSchema(params ANDCField[] fields)` defaults to `Cpu`. Pass the target first to change it. Invalid definitions can throw `ArgumentException` at construction. Changing the original field later does not reconfigure the schema.

| Member | Contract |
| --- | --- |
| `Count`, `this[i]`, `IndexOf(key)` | Resolve once. Handle −1 before indexing. |
| `Target`, `Fingerprint` | Compare the 64-bit fingerprint across processes. In one stream, use the same schema object. |
| `FieldOffset(i)`, `FieldCapacity(i)`, `RawCapacity` | Byte offsets and sizes in frame storage, not wire offsets. |
| `MinPacketSize`, `MaxPacketSize` | Lower bound and safe allocation in bytes. Send only the actual length. |

`Compact(target, maxCorrections, fields)` and `BoundedCompact(target, fields)` create fixed-shape schemas. For mapped rotations use `CompactPose(model, maxCorrections, thresholdDegrees, target)` or `BoundedPose(model, maxDegrees, target)` with an `ANDCVectorModel`. Inspect `IsCompact`, `IsBoundedCompact` and `MaxCorrections`. [Layout differences](architecture.md#formats)

`FieldBits(i)` reports the field precision before budget fitting, not the number of bytes on the wire. A packed quaternion also needs two bits for the omitted component.

## ANDCFrame {#frame}

| Calls | Details |
| --- | --- |
| `Clear()`, `Remove(i)`, `Has(i)` | Clear all presence flags, clear one, or test one. An empty array is present. |
| `TrySet<T>(i, value)`, `TryGet<T>(i, out value)` | Matching unmanaged scalar type, no numeric conversions. |
| `TrySetArray<T>`, `TryGetArray<T>` | Copies from `T[]` or `ReadOnlySpan<T>`. Reads a borrowed span; copy before mutation or decoding again. |
| `TrySetBytes(i, bytes)`, `Bytes(i)` | Validates serialized field data; check `Has` to distinguish absent from empty. |
| `TrySetString` / `GetString`, `TrySetStrings` / `GetStrings` | UTF-8. Null strings become empty. A null array fails. Getters can allocate. |

## ANDCStream {#stream}

Signatures only. The short encoder overload uses the entire buffer as its budget.

```text
bool TryEncode(ANDCFrame source, byte[] packet, out int written)
bool TryEncode(ANDCFrame source, byte[] packet, int offset, int budget, out int written)
bool TryDecode(byte[] packet, int length, ANDCFrame destination)
bool TryDecode(byte[] packet, int offset, int length, ANDCFrame destination)
```

Offsets and lengths count bytes. Failed encoding returns false and zero bytes; do not send the old buffer. Failed decoding preserves the previous frame. Successful decoding replaces it, not just present fields. `Search` defaults to `PoseSearch.Adaptive` for bounded poses.

**Compact/2 predictors (0.3.0).** Call `WithAlternatives(params ANDCVectorModel[] models)` once on the result of `BoundedCompact` or `BoundedPose`. It returns a new schema with the primary at index 0 and one to three distinct alternatives. Construct both frames and the stream from that result. Iterate `0 <= i < schema.CandidateCount`; compare `schema.Candidate(i).Fingerprint` across endpoints, not the index. [Example and matching rules](models.md#model-selection)

- `SelectionInterval` defaults to 1 (search every encode). With 30, up to 29 more successful encodes reuse the winner. If it no longer fits the byte budget the search resumes immediately.
- Read `LastCandidate` only after a successful Compact encode or decode. It starts at −1. A failed call does not identify a new candidate.
- `QuantizeCorrections` initially follows the primary model. Set it on the sending stream for all candidates. This allows [8-bit numeric corrections](packets.md#numeric-corrections), not lower precision for rotations. Update readers first.

## ANDCAnalyzer {#analyzer}

`Measure(frame, budget = 65535)` runs a round trip. Check `Rejected` alongside `Frames` before interpreting `Savings` (a fraction), `MaxPacketBytes`, `EncodeMicroseconds` and `DecodeMicroseconds`. For each field inspect `analyzer[i].PeakError`, `Violations` and `Blocks(mode)`. Use it in a [separate measurement run](measurement.md).
