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

1. **`K13A.ANDC` not found:** check the [installed package](quickstart.md#install-the-package). If the script uses an asmdef, add `K13A.ANDC` to its assembly references.
2. **`Check the byte budget and control count.`** The Data Loopback sample disables itself after this error. Restore 64 controls, set the budget to 160 B, use values in [0,1] and restart Play Mode. Compare [block sizes](compression.md) before lowering the budget.
3. **Only the shader fails:** send the same 93 B ramp to C# and the [Read Field shader](shaders.md). Validate CRC first. If valid, expect 1 at pixel 63 of field 1, not at pixel 0: the ramp starts at zero.
4. **No Profile Analyzer or `--method channels`:** check that both the Unity package and the [training folder](training.md#setup) use 0.4.0 or later. Updating Unity does not replace a separate copy of the trainers.

For an [issue](https://github.com/kibalab/ANDC/issues), include Unity version, platform, target, field order and policies, model fingerprint, byte budget, actual length and a small synthetic reproduction. Do not include private recordings.
