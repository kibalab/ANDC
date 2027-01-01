# Troubleshooting

Start with the [first packet](quickstart.md) and no transport. Then restore your schema, your data, the budget and finally the transport, one at a time. Record the first call that returns false.

## Diagnose unexpected results {#diagnose-unexpected-results}

| Symptom | Check first |
| --- | --- |
| A setter fails | Type, index, element count and UTF-8 byte capacity. Clear stale values explicitly. |
| Encode returns false | Same local schema instance, available space after offset, full required fields for Compact, and the hard budget. |
| Decode returns false | Compare fingerprints, actual unpadded length and CRC. Confirm the layout at both ends. |
| No neural blocks | Check target, model shape, full array length and correction cost. Constant blocks bypass the predictor. |
| Shader returns zero | Distinguish a failed lookup from zero. Check texture format, field index, schema and the CRC pass. |
| Hand drifts despite small angular error | Compare hierarchy, local axes and parent rotations. Measure endpoint distance separately. |

## Isolate the failing step {#isolate}

1. **No namespace:** check the package path and assembly reference. Use one package copy. Python cannot fix a Unity assembly error.
2. **Unexpected sizes:** retry at `MaxPacketSize`. Compare a constant input, a ramp and a single outlier. Check `Rejected`, actual length and [block choices](compression.md). Do not count stale output after failure.
3. **Only shaders fail:** compare the actual byte length and first four bytes with the CPU packet. Disable sRGB conversion, filtering and mipmaps. Recreate the layout after a schema change. Use the [correct include](hlsl.md).

For an [issue](https://github.com/kibalab/ANDC/issues), include Unity version, platform, target, field order and policies, model fingerprint, byte budget, actual length and a small synthetic reproduction. Do not include private recordings.
