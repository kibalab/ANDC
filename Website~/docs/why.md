# When to use ANDC

Use ANDC when a receiver needs **the latest state**, such as 128 dimmer levels, a sensor bank or a rig pose. Each update is independent. Losing update 41 does not prevent decoding 42, but it does not recover a trigger sent only in 41. Send one-shot events over a delivery mechanism that meets your reliability requirements.

## Compare the alternatives {#compare}

| Option | Good starting point | Trade-off |
| --- | --- | --- |
| FP16 | Fixed 2 B per scalar | Precision depends on magnitude. Check the entire input range. |
| LZ4 | Repeated byte sequences, exact recovery | Does not exploit a numeric error allowance. The CPU target can also select it per block. |
| Inter-frame delta | Slowly changing values with a reliable baseline | A missing reference can break later updates. ANDC integer deltas stay within one block. |
| ANDC | Exact IDs alongside bounded measurements or rotations | Both endpoints need the schema. Headers can outweigh savings on small inputs. |

## Choose a starting point {#choose}

1. Group values that change together. One Boolean alone needs 21 B in a standard packet. Already compressed or random bytes may also grow. Start with the [model-free example](quickstart.md).
2. Keep IDs exact. Specify acceptable error in application units, then select the [target](schema.md) for the least capable reader. Choose Gpu if a shader needs the predictor.
3. Consider training only if channels are correlated **within each update**. Compare the same held-out data with and without the predictor. Check [peak size, rejections and CPU time](benchmarks.md), not just average savings.
