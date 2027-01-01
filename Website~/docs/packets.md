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

```mermaid
flowchart TD
    Header["0..15 : Header"] --> Sequence["16..19 : Sequence"]
    Sequence --> Directory["20..21 : Directory"]
    Directory --> Prefix["22..24 : Block prefix"]
    Prefix --> Levels["25..88 : 64 levels"]
    Levels --> CRC["89..92 : CRC32"]
```

- `5D 00` gives 93 bytes. `18` means cap 24 with no flags. `01` means two fields.
- `2A 00 00 00` is sequence 42. `59 00` puts the exclusive end at byte 89, immediately before the CRC.
- Offset 22 contains mode 2. `00 01` means 256 **decoded** bytes. The 64 one-byte levels begin at offset 25.
- Size: 16 header + 4 sequence + 2 directory + 3 prefix + 64 levels + 4 CRC = 93 B.

## Compact variants {#compact-variants}

Both variants have an 8 B fingerprint and a trailing 4 B CRC32. Neither contains magic, a total length, presence bits or a field directory. Keep the actual packet length. Fields must be present and have their full schema size.

| Layout | Payload between fingerprint and CRC |
| --- | --- |
| Compact/1 | Fixed slots; optionally a final model latent and four-byte joint corrections |
| Compact/2 | One control byte, fixed slots and one required final model array or its fallback |

For Compact/2, test special controls first: 16 means packed array, 20 raw array, 24 raw fixed fields and raw array. For predicted rotations, bit 7 adds an absolute joint mask and replacement values; bits 6–5 select the schedule; bit 4 is clear; bits 3 and 2 select masked and narrow corrections; bits 1–0 count saved exponent bytes. Absolute replacements cannot use narrow corrections. A predicted numeric block uses control 0.

The schema distinguishes versions. Do not guess a layout from the first byte. For residual token packing, exponent recovery and the canonical fingerprint, see the [bit-level specification](https://github.com/kibalab/ANDC/blob/main/Packages/com.kibalab.andc/Documentation~/Data.md) and [schema implementation](https://github.com/kibalab/ANDC/blob/v0.2.1/Packages/com.kibalab.andc/Runtime/Data/ANDCSchema.cs).
