# Training data and models

Train a model when channels vary together and a model-free [baseline](measurement.md) leaves room for improvement. A near-constant field is already cheap. If every example is constant the vector trainer rejects the dataset.

Work from a repository checkout, or adjust the paths to the extracted package. Install NumPy and PyTorch in an isolated Python environment. The reference training environment used Python 3.10, NumPy 1.26.4 and PyTorch 2.11.0 on CPU. Neither Python nor trained weights ship with the runtime.

## Learn a vector block {#learn-a-vector-block}

1. Capture one row per update. Keep the same column order, scale and units for training, evaluation and deployment. For example, record 128 normalized controls as 128 columns.
2. Save a headerless CSV or a two-dimensional `.npy` array. Each row needs 4 to 1,024 finite components. Reserve a separate recording for evaluation rather than alternating rows of one smooth sequence.
3. Train and inspect the holdout estimates.

```sh
python Packages/com.kibalab.andc/Tools~/train_vectors.py train.csv Levels.andc --test holdout.csv --bytes 32 --tolerance 0.002
```

`--bytes` sets the latent budget (4 to 200 in steps of 4), not the complete packet length. `--rank` accepts 4 to 128 in steps of 4. Use `--rotations` for unit xyzw groups or matched `.andcposes` files; tolerance then uses degrees.

Rotation training needs **at least two rotations per row**: 8 to 1,024 columns in groups of four, or two or more mapped joints in an `.andcposes` file. A rotation gives three model features, below the minimum latent width of four on its own. For a single joint, use a `Quaternion` field without training.

Copy `Levels.andc` into `Assets`. The `ANDV` header selects the `ANDCVectorModel` importer. Assign that asset to `levelsModel` in this example:

```csharp
var field = new ANDCField("levels", FieldType.Float32Array, 128)
{
    policy = CompressionPolicy.ErrorBounded,
    tolerance = 0.002f,
    model = levelsModel
};
var schema = new ANDCSchema(DecoderTarget.Gpu, field);
```

The input width must match the field. A 128-column model can represent 128 floats or 64 two-component vectors with the same lane order. A shorter standard array bypasses prediction. The deployed encoder checks the field's `tolerance`, not the trainer's `--tolerance`.

## Fit repeated channels {#channel-selection}

Use `--method channels` for repeated lighting cues or correlated expression controls. It is a linear predictor, not a neural network. It selects input channels that reduce correction bytes and predicts each output from one selected channel or a frequent value. Continuous fades may compress better with the default neural trainer. Compare both against packing on the same held-out recording.

```sh
python Packages/com.kibalab.andc/Tools~/train_vectors.py cues.csv CueChannels.andc --method channels --test unseen.csv --bytes 36 --tolerance 0.002
```

Use a separate headerless CSV or numeric `.npy` file with 4–256 columns in [0,1] for each split. Keep the same channel order. Fitting samples up to 4,096 training rows; evaluation never changes the weights. Use at least two training rows. The CPU trainer expects 8-bit precision (1/510 ≤ tolerance < 1/254). The latent limit is 8–132 B in increments of four, not a packet limit. For example, the model may select 16 inputs and use 20 latent bytes under a 36 B limit.

Import the result like any numeric ANDV, enable **Quantize Corrections** on the model, and use Bounded Compact with the same range and tolerance. The printed Compact/2 sizes include 13 B of overhead and estimated packing fallbacks. Verify with [Profile Analyzer](#profile-analyzer); floating-point rounding can affect the choice. For `N` normalized components budget 13 + N bytes for packing, before outer framing. Use your own licensed recordings for training and distribution.

## Compare profiles in Unity {#profile-analyzer}

Open **ANDC > Profile Analyzer**. Use a recording you did not train on. Select Humanoid clips with their rig and sample rate, a matching `.andcposes` file, or a headerless CSV of fixed-width 0..1 controls. Pose recordings contain local joint rotations only. Analysis uses constant hips (position 0,1,0 and identity rotation), not measured root movement.

Choose up to four compatible models. The analyzer tests them separately and as a group (first model first). Controls include an untrained packed baseline. Use the same selection interval and numeric Q8 setting as the sender. **Packet Limit** applies to ANDC alone; zero uses the schema maximum. An optional framing preset adds overhead for comparison and may enable pose retries. It does not simulate other traffic.

Run **Analyze**. Each accepted packet is decoded and checked against your absolute component or angular limit. Ranking favors zero violations, then fewer rejections, lower P99, peak and mean packet size. No model is recommended without full acceptance and mean savings. Percentiles and savings describe accepted samples only. Editor CPU times exclude input loading, rendering and network latency. **Export CSV** separates packet, framing and reference bytes. Repeat with another recording before deploying.

## Learn a humanoid pose {#learn-a-humanoid-pose}

Use **ANDC > Export Training Poses** with a Humanoid Animator and representative clips. Save `train.andcposes` and export separate clips on the same rig to `holdout.andcposes`. Each `ANDP` row contains ordered, non-Hips local rotations. Hips and root motion are not learned.

```sh
python Packages/com.kibalab.andc/Tools~/train.py train.andcposes Performer.andc --test holdout.andcposes --packet-bytes 128 --corrections 1 --linear
```

This trains an adaptive `AND2` pose model. The 128 B budget is for the dedicated pose format, including its header and one reserved correction. It is not a Compact packet cap. Import `Performer.andc` to get an `ANDCModel` and its `VectorModel` subasset. Continue with [rig binding](poses.md).

- `--linear` fits a rotation basis without quadratic decoder terms. Omit it to compare the nonlinear model at the same budget.
- `--linear --calibrate` refines the basis and gains on CPU. Use a separate output and the same test set; additional training is not a guarantee of smaller packets.
- For the older `AND1` layout use `--latent 64` instead of the adaptive options. AND1 cannot use Compact.

Distribute the **same exported file** to receivers. An identically named model trained again can have different weights. Recreate streams and shader layouts after a change. Compare packet sizes, rejected frames and errors on new motion before replacing a deployed model.
