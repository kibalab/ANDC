# Binary layouts

All byte offsets start at zero. Multi-byte numbers are little-endian; bit fields are packed least-significant bit first. The endpoints agree on the layout out of band. A file magic such as `AND2` identifies a model, not a standard data packet.

## Standard packet {#standard-packet}

| Offset | Bytes | Contents |
| --- | ---: | --- |
| 0 | 4 | ASCII `ANDC` |
| 4 | 8 | First eight bytes of SHA-256 over the serialized schema definition |
| 12 | 2 | Total byte count, including CRC |
| 14 | 1 | Bit 7: presence mask. Bit 6: raw fixed fields. Bits 0–5: precision cap. |
| 15 | 1 | Field count minus one |
| 16 | Optional | One presence bit per field, rounded up to whole bytes. No mask means all present. |
| Next | Variable | Fixed slots, then padding to a byte boundary. Missing fixed fields still occupy slots. |
| Next | 2 per variable field | Exclusive block end as an absolute byte offset from packet start |
| Next | Variable | Present variable blocks in schema order. No bytes for an absent block. |
| Length − 4 | 4 | IEEE CRC32 of all preceding bytes |

To locate the directory, add `ceil(fixedBits / 8)` to the offset after the optional mask. Sum the following widths over **all fixed fields**. A Bool uses one bit. Otherwise start with `p = schema.FieldBits(i)`; for FixedBudget use the smaller of that value and the packet cap. Raw fixed mode or `p = 32` uses 32 bits per component, including all four quaternion components. Otherwise use `2 + 3p` bits per quaternion and `p` bits per component for other types.

A variable block starts with `mode:u8` and **decoded** `byteLength:u16`. Subtract consecutive directory offsets for its encoded length, using the end of the directory as the first start. An empty present block has a prefix; a missing block does not.

| ID | Mode | Body |
| --- | --- | --- |
| 0 | Raw | Original bytes |
| 1 | Constant | One element |
| 2 | Packed | Bit-packed values at field precision |
| 3 | IntegerRange | Width byte, minimum int32, unsigned offsets |
| 4 | Palette | Count byte, 2–16 entries and packed indices |
| 5 | Sparse | Increasing uint16 indices with nonzero elements |
| 6 | Runs | Repeated uint16 length and value |
| 7 | Delta | Width byte, first int32, packed ZigZag differences |
| 8 | Lz4 | LZ4 block without a length prefix |
| 9 | Neural | Model-sized latent followed by sorted corrections |

## Trace the 93 B example {#trace-the-93-b-example}

The first 32 bytes of the [quickstart](quickstart.md) packet are shown with hexadecimal row offsets:

```text
00  41 4E 44 43  9E FD 91 A4
08  8A A6 B9 F3  5D 00 18 01
10  2A 00 00 00  59 00 02 00
18  01 00 04 08  0C 10 14 18
```

The complete packet in byte order (decimal offsets, inclusive):

| Offset (size) | Contents |
| --- | --- |
| 0–15 (16 B) | Header |
| 16–19 (4 B) | Sequence |
| 20–21 (2 B) | Directory |
| 22–24 (3 B) | Block prefix |
| 25–88 (64 B) | 64 levels |
| 89–92 (4 B) | CRC32 |
| **Total** | **93 B** |

- `5D 00` gives 93 bytes. `18` means cap 24 with no flags. `01` means two fields.
- `2A 00 00 00` is sequence 42. `59 00` puts the exclusive end at byte 89, immediately before the CRC.
- Offset 22 contains mode 2. `00 01` means 256 **decoded** bytes. The 64 one-byte levels begin at offset 25.

After encoding the original ramp in `ChannelLoopback.Start`, print the first 32 bytes. Changing the target or keys changes the fingerprint.

```csharp
Debug.Log(System.BitConverter.ToString(packet, 0, 32));
```

## Compact variants {#compact-variants}

Both variants have an 8 B fingerprint and a trailing 4 B CRC32. Neither contains magic, a total length, presence bits or a field directory. Keep the actual packet length. Fields must be present and have their full schema size.

| Layout | Payload between fingerprint and CRC |
| --- | --- |
| Compact/1 | Fixed slots; optionally a final model latent and four-byte joint corrections |
| Compact/2 | One control byte, fixed slots and one required final model array or its fallback |

For Compact/2, test special controls first: 16 means packed array, 20 raw array, 24 raw fixed fields and raw array. Control 28 is numeric only. For predicted rotations, bit 7 adds an absolute joint mask and replacement values; bits 6–5 select the schedule; bit 4 is clear; bits 3 and 2 select masked and narrow corrections; bits 1–0 count saved exponent bytes. Absolute replacements cannot use narrow corrections.

### Optional quantized corrections {#numeric-corrections}

Update CPU decoders and rebuild GPU shaders **before enabling** this option. Enable **Quantize Corrections** on the numeric ANDV importer or set `stream.QuantizeCorrections = true` on the sender. The default is off. Older readers reject control 28. New readers accept both forms without changing weights or the schema fingerprint.

Compact/2 byte 8 selects the representation. After the fixed fields and latent, control 0 carries zero or more `index:u16le, value:f32le` records. Control 28 (`0x1C`) carries one or more of the following records, ending immediately before the four-byte CRC:

| Total scalar components | Index | Quantized replacement code |
| --- | --- | --- |
| 1–256 | u8 | u8 |
| 257–1,024 | u16le | u8 |

Indices count scalar components from zero, including vector axes, and strictly increase. Reconstruct each code as `min + code * ((max - min) / 255)`. This mode applies only to bounded numeric arrays with at most eight bits of packed precision, not rotations. The encoder verifies every replacement and falls back if one fails or packing is smaller. For 128 floats and a 12 B latent with no fixed fields, five corrections cost 35 B instead of 55 B. At 8 bits per value, dense packing takes 141 B.

The schema distinguishes versions. Do not guess a layout from the first byte. For residual token packing, exponent recovery and the canonical fingerprint, see the [bit-level specification](https://github.com/kibalab/ANDC/blob/v0.3.0/Packages/com.kibalab.andc/Documentation~/Data.md) and [schema implementation](https://github.com/kibalab/ANDC/blob/v0.3.0/Packages/com.kibalab.andc/Runtime/Data/ANDCSchema.cs).

## Dedicated pose packets {#dedicated-pose}

The [dedicated codec](poses.md) writes a 32 B prefix, not the four-character model file signature. There is no embedded length or CRC. Check both length and integrity in your transport.

| Offset | Contents |
| --- | --- |
| 0–2 | ASCII `AN` followed by byte 1 or 2 |
| 3 | AND1: latent width K. AND2: number of corrections sent |
| 4–11 | First eight bytes of the SHA-256 digest of the model file |
| 12–23 | Hips local position xyz, three Float32 values |
| 24–31 | Normalized Hips rotation xyzw, four signed Int16 values scaled by 32,767 |

AND1 appends K bytes. AND2 appends the model-sized latent and 4 B per correction. [Packing and padding](https://github.com/kibalab/ANDC/blob/v0.3.0/Packages/com.kibalab.andc/Documentation~/Humanoid.md#format-and-limits)
