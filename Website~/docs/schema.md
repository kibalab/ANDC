# Fields and error limits

## Define the shared contract {#define-the-shared-contract}

Use **Create > ANDC > Data Profile** and call `profile.CreateSchema()`, or pass ordered `ANDCField` values to `new ANDCSchema(target, ...)`. A profile asset defaults to `Portable`; the constructor without a target defaults to `Cpu`. Set it explicitly when migrating between the two.

| Target | Readers | Available variable block modes |
| --- | --- | --- |
| `Portable` | C#, HLSL | Raw, constant, packed, integer range, palette |
| `Gpu` | C#, HLSL | Portable plus sparse and neural |
| `Cpu` | C# | Gpu plus runs, integer delta and LZ4 |

A target controls which representations the encoder may emit. Choosing `Gpu` does not move encoding to the GPU.

Use 1 to 256 nonblank, unique keys. Comparison is ordinal and case-sensitive. The schema fingerprint covers the target, ordered field definitions, layout and referenced model fingerprints. Reordering fields, even with the same names, changes the contract. Compare `schema.Fingerprint` at both endpoints and regenerate shader layouts on changes.

## Choose a field {#choose-a-field}

| Type ID and `FieldType` | Input | Capacity |
| --- | --- | --- |
| 1 `Bool`, 2 `Int32`, 3 `Float32` | `bool`, `int`, `float` | One value |
| 4 `Vector2`, 5 `Vector3`, 6 `Quaternion` | Corresponding Unity type | One value |
| 7 `UTF8String`, 8 `RawBytes` | String or bytes | Bytes |
| 9 `BoolArray`, 10 `Int32Array`, 11 `Float32Array` | Array or read-only span | Elements |
| 12 `Vector2Array`, 13 `Vector3Array`, 14 `QuaternionArray` | Array or read-only span | Elements |
| 15 `UTF8StringArray` | `string[]` | 2 + sum of (2 + UTF-8 byte count) |

Capacity is a maximum for standard packets. `FieldCapacity(i)` returns **bytes**, even for numeric arrays. The schema constructor rejects a worst-case packet larger than 65,535 B. Split oversized schemas before allocating a stream.

Example: `new ANDCField("levels", FieldType.Float32Array, 64)` holds 64 elements, so `schema.FieldCapacity(i)` is 256. The string array `["A", "한"]` requires 10 bytes: 2 for the count, 4 for two lengths and 4 for the text.

## Pick a policy for each field {#pick-a-policy-for-each-field}

- **Lossless** preserves the original bytes, including floating-point bit patterns. This is the default and the only policy for booleans, integers, strings and raw bytes.
- **ErrorBounded** checks reconstruction against a positive `tolerance`. Set `minimum` and `maximum` for non-rotations; defaults are 0 and 1. Standard packets can use exact values when quantization fails. A byte limit can still reject the packet.
- **FixedBudget** starts at `bits` per component (default 12, range 2 to 24). Under pressure, standard packets can lower the shared precision cap for these fields. It is neither a packet size guarantee nor an error guarantee.

## Specify the error in the right units {#specify-the-error-in-the-right-units}

In a C# method with `using K13A.ANDC;`:

```csharp
var position = new ANDCField("position", FieldType.Vector3)
{
    policy = CompressionPolicy.ErrorBounded,
    minimum = -16f,
    maximum = 16f,
    metric = ErrorMetric.Euclidean,
    tolerance = 0.001f
};
var schema = new ANDCSchema(DecoderTarget.Gpu, position);
```

If coordinates are in meters, this limits the position error to 1 mm in total. With the default `Component` metric, 1 mm on each axis would allow a distance of about 1.73 mm.

| Metric | Reconstruction test |
| --- | --- |
| `Component` | Absolute error per scalar component ≤ tolerance |
| `Relative` | Absolute error ≤ `max(absoluteFloor, tolerance * abs(input))` |
| `Euclidean` | Length of each vector difference, or one norm for the entire `Float32Array` |
| Quaternion | Shortest rotation angle in degrees, treating q and −q as equal |

`Relative` and `Euclidean` require `ErrorBounded` on a `Cpu` or `Gpu` schema and cannot be used with quaternions. For `Relative`, set `absoluteFloor` above zero if tiny inputs need not be exact. For `Euclidean` on a `Float32Array`, bit selection uses the square root of capacity, even for shorter arrays.
