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

A standard packet with one Boolean takes 21 B. With 32 separate Boolean fields it takes 24 B: 20 B of framing and 4 B of bits if all are present. Group values that arrive together. Do not delay an urgent update just to fill a packet.

Keep IDs lossless. Set tolerances in the units you transmit. Choose [Gpu](schema.md) for a shader that needs a predictor. Train only if the channels are related **within one update**. Compare [peak size, rejections and CPU time](measurement.md) on the same recording with and without the model.
