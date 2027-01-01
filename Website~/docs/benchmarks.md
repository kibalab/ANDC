# Benchmark results

These are [recorded validation runs](https://github.com/kibalab/ANDC/blob/main/Validation~/ANDC.md#measurements) on Unity 2022.3.22f1, Windows x64 Mono Player, Direct3D 11, i9-13900K and RTX 4090. Inputs here are synthetic. Timings cover C# even for the Gpu target, not shader execution, network latency or rendering.

## Size and time {#size}

B means bytes. Triples are minimum / mean / maximum. One number means constant size. Savings = 1 − total packet bytes / total input bytes. Packet sizes include framing but exclude the shared model and schema.

| Input | Raw B | Packet B | Saved | Encode / decode (µs) |
| --- | ---: | ---: | ---: | ---: |
| 32 flags + 16 levels | 96 | 42 | 56.25% | 1.00 / 0.73 |
| 52 rotations, 52 weights, position, level and flag | 1,057 | 297 | 71.90% | 21.05 / 4.73 |
| 128 lighting channels (Gpu) | 512 | 37 / 41.64 / 153 | 91.87% | 7.61 / 3.62 |
| Mixed (Cpu), mean source | 5,116 | 1,465 / 1,535.62 / 1,615 | 69.98% | 39.93 / 11.84 |
| 340 B budget, 4,096 updates | 1,540 | 337 | 78.12% | 25.65 / 7.55 |

## Error and headroom {#error}

- **Lighting:** 1,153 of 1,200 unseen inputs used the predictor. Mean absolute error was 0.000108; peak 0.001986 against a limit of 0.002. The peak packet took **3.7 times the mean**. A 42 B budget would not accommodate it.
- **Mixed:** Across 2,048 updates, savings ranged from 62.13% to 72.20%. All 262,144 levels met the 0.002 limit and exact fields matched. In a separate single-Boolean test, **1 B grew to 21 B**.

## Continuous run {#continuous}

After 128 warm-ups, a separate loop of 30,000 updates averaged 289.31 B under a 300 B limit. Writing values through decoding and ID checks took 21.30 µs median, 35.20 µs p95, 56.80 µs p99 and 188.40 µs peak. The measured thread allocated no managed bytes. All 310 intentionally corrupted copies were rejected without changing the destination. This does not measure delivery or frame loss. [Measure your own workload](measurement.md).
