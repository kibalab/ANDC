# Measurement and diagnostics

## Measure accepted and rejected updates {#measure-accepted-and-rejected-updates}

Use the [quickstart](quickstart.md) schema. In this snippet `capture` is an enumerable of populated `ANDCFrame` instances sharing that schema. To measure a live stream, create one analyzer before capture and call `Measure` on each update before reusing the source frame.

```csharp
var stats = new ANDCAnalyzer(schema);
foreach (var frame in capture)
    stats.Measure(frame, budget: 160);

Debug.Log($"Accepted {stats.Frames}, rejected {stats.Rejected}");
if (stats.Frames > 0)
{
    Debug.Log($"{stats.MeanPacketBytes:F2} B mean, {stats.MaxPacketBytes} B peak");
    Debug.Log($"Savings {stats.Savings:P2}, encode {stats.EncodeMicroseconds:F2} us");
    Debug.Log($"Field 1: peak {stats[1].PeakError}, violations {stats[1].Violations}");
}
```

`Measure` runs an extra encode and decode. It returns false and increments `Rejected` if encoding fails. It does not measure transport, time spent waiting for the next frame, or shader execution. Log after the run. The built-in analyzer uses a new default stream. To compare different `PoseSearch` settings, run your own streams with each setting and count the returned lengths and failures.

| Metric | Interpretation |
| --- | --- |
| `Frames`, `Rejected` | Accepted and failed encodes. Rejection rate = rejected / (accepted + rejected). |
| `Savings` | 1 − total packet bytes / total present source bytes for accepted frames. Negative means expansion. |
| `MinSavings`, `MaxSavings` | Per-frame extremes excluding empty sources. Not averages. |
| `MinPacketBytes`, `MeanPacketBytes`, `MaxPacketBytes` | Include framing and CRC. Exclude the shared model, schema and transport. |
| `stats[i].Blocks(BlockMode.Neural)` | Number of uses, not proof the model beat another configuration. |
| `PeakError`, `MeanError`, `Violations` | Errors in the field's metric. Violations count mismatches or samples beyond the limit, not network losses. |

## Compare two encoders fairly {#compare-two-encoders-fairly}

Replay the same held-out inputs at the same tolerance and byte limit. Keep the decoder target fixed. Start without a model, then repeat with the model. Use a new schema and frames for each configuration. Report rejected updates as well as sizes: a lower mean is misleading if expensive frames disappeared.

For example, a 260 B source and 93 B packet save 64.23% (2.80:1). If instead only the 33 B constant packet were accepted, the average would look better but the moving signal would be missing.

## Diagnose unexpected results {#diagnose-unexpected-results}

| Symptom | Check first |
| --- | --- |
| A setter fails | Type, index, element count and UTF-8 byte capacity. Clear stale values explicitly. |
| Encode returns false | Same local schema instance, available space after offset, full required fields for Compact, and the hard budget. |
| Decode returns false | Compare fingerprints, actual unpadded length and CRC. Confirm the layout at both ends. |
| No neural blocks | Check target, model shape, full array length and correction cost. Constant blocks bypass the predictor. |
| Shader returns zero | Distinguish a failed lookup from zero. Check texture format, field index, schema and the CRC pass. |
| Hand drifts despite small angular error | Compare hierarchy, local axes and parent rotations. Measure endpoint distance separately. |
