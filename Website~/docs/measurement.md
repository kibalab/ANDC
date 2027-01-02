# Measurement and diagnostics

## Measure accepted and rejected updates {#measure-accepted-and-rejected-updates}

Append the following to [`ChannelLoopback.Start`](quickstart.md#run-a-round-trip) with the original ramp in `levels`. All three inputs use the same `schema` and a 160 B limit.

```csharp
var outlier = (float[])levels.Clone();
outlier[0] = 1.5f;
var stats = new ANDCAnalyzer(schema);
foreach (var sample in new[] { new float[64], levels, outlier })
{
    if (!source.TrySet(0, 42) || !source.TrySetArray(1, sample))
        throw new System.InvalidOperationException("Bad sample");
    stats.Measure(source, budget: 160);
}

Debug.Log($"Accepted {stats.Frames}, rejected {stats.Rejected}");
if (stats.Frames > 0)
{
    Debug.Log($"{stats.MeanPacketBytes:F2} B mean, {stats.MaxPacketBytes} B peak");
    Debug.Log($"Savings {stats.Savings:P2}, encode {stats.EncodeMicroseconds:F2} us");
    Debug.Log($"Field 1: peak {stats[1].PeakError}, violations {stats[1].Violations}");
}
```

Expect `Accepted 2, rejected 1`. The 33 B and 93 B packets average 63 B. The 285 B packet does not fit and is absent from the mean.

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

Here `Savings` is `1 − (33 + 93) / (2 × 260) = 75.77%`. Rerunning with a fresh analyzer and a 300 B limit admits all three packets. Savings drop to `1 − 411 / 780 = 47.31%`, but now all three updates arrive at the decoder.

## Diagnose unexpected results {#diagnose-unexpected-results}

If `Rejected` rises but `Violations` stays zero, retry with `schema.MaxPacketSize`. A rejection is a missing measurement, not a reconstruction with zero error.

[Troubleshoot by symptom](troubleshooting.md) · [Compare recorded results](benchmarks.md)
