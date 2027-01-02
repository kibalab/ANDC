# Block selection and quantization

In a standard packet, a fixed scalar has a known bit offset for each precision cap. Each **variable field** gets its own block. A field's policy defines which errors are allowed; its block mode describes how this particular update was stored.

## Three packets from one schema {#three-packets-from-one-schema}

These results use the [quickstart](quickstart.md) sequence number and 64 levels in Unity 2022.3.22f1. The source values occupy 260 B in all three cases.

| Input | Chosen mode | Block body | Complete packet |
| --- | --- | ---: | ---: |
| All zeros | Constant | 4 B | 33 B |
| `i / 63f` for i = 0…63 | Packed | 64 B | 93 B |
| Same ramp, first element set to 1.5 | Raw | 256 B | 285 B |

The [29 B overhead](packets.md#trace-the-93-b-example) is 16 B for the header, 4 for the sequence, 2 for the directory, 3 for the block prefix and 4 for CRC. The outlier cannot be represented in [0, 1]. The encoder keeps the original floats instead of clipping the value. With a 100 B limit the first two packets fit; the third is rejected. Outliers affect a whole block, so grouping channels with similar ranges can help.

## How a standard block is chosen {#how-a-standard-block-is-chosen}

1. Start with raw bytes. Scan exact representations allowed by the [target](schema.md). If all elements are identical, the encoder can store one constant and stop. Other candidates include small palettes, integer offsets and sparse nonzero elements.
2. For a full array with a model, try a quantized prediction. The latent data **plus corrections** must beat both the planned lossless size and the packed size. If it does, write the prediction and stop. Otherwise continue to step 3.
3. Try packed values if they are smaller and meet the policy. For eligible CPU blocks the encoder can also attempt LZ4 if packing did not win.
4. Otherwise emit the selected lossless representation. This ordered search does not enumerate every possible encoding.

If one fixed scalar fails quantization, standard packets switch **all fixed scalars** to raw widths. This does not force variable blocks to become raw. If the result exceeds the byte budget, only `FixedBudget` fields can lose precision on retry. This retry reuses blocks from the same encode, never from a previous packet.

## Uniform quantization {#uniform-quantization}

For a value inside the configured range and a width of b bits:

```text
M = 2^b - 1
code = floor((x - low) * M / (high - low) + 0.5)
decoded = low + code * ((high - low) / M)
```

In exact arithmetic, the largest rounding error is half a step. For [0, 1] with a 0.002 limit we need at least 250 intervals. Seven bits give 127; eight give 255. The encoder checks the actual floating-point reconstruction, not just this estimate. The ramp above measured a peak error of 0.001867.

For a unit quaternion, store the index of the largest absolute component in two bits and normalize its sign. Quantize the other three in [−1/√2, 1/√2]. Recover the omitted magnitude from unit length. At 11 bits per component this takes 35 bits, not 44. The bounded check uses angular distance, not four component errors.

## What the model contributes {#what-the-model-contributes}

The predictor encodes **one vector at a time**. It does not predict frame t from frame t−1. A dense projection maps the current vector to coefficients. Quantization groups up to 16 coefficients under one exponent; groups of four share a width. The decoder projects coefficients and, for nonlinear models, their squares back to the output space.

In a standard neural block, a component outside tolerance is replaced with its original float; rotation corrections replace whole joints. If the corrections make the block too big, another representation wins. Compare the [measured packet cost](measurement.md) before deploying a [trained model](training.md).
