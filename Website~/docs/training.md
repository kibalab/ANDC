# Training data and models

Already have a `.andc` file? [Identify and assign it in Unity](models.md#model-formats) without retraining. `Levels.andc` and `Performer.andc` below are outputs of the training commands, not package assets.

## Prepare the training folder {#setup}

**ANDC 0.4.0:** To produce `Levels.andc` or `Performer.andc`, keep your installed package. In a new writable folder, extract the [0.4.0 package ZIP](https://github.com/kibalab/ANDC/releases/download/v0.4.0/com.kibalab.andc-0.4.0.zip) into `Packages/com.kibalab.andc/`. Check that `Packages/com.kibalab.andc/Tools~/train.py` and `train_vectors.py` exist. Run the commands from the folder **containing** `Packages/`. Do not use Unity’s package cache. The examples overwrite files with the same names.

Install [ANDC 0.4.0](quickstart.md) in Unity for **ANDC > Profile Analyzer**. The same release includes `Tools~/channels.py` for `--method channels`.

Use a Python 3.10 virtual environment with NumPy and PyTorch. To reproduce the CPU runs, activate it and install:

```sh
python -m pip install numpy==1.26.4 torch==2.11.0
python -c "import numpy, torch; print(numpy.__version__, torch.__version__)"
```

Check that the output starts with `1.26.4 2.11.0`. The PyTorch build can add a suffix such as `+cpu` or `+cu128`.

## Learn a vector block {#learn-a-vector-block}

Start in the [training folder with Python ready](#setup).

Use a headerless CSV or a 2D numeric `.npy` file. Each row is one update with 4–1,024 finite values. Use the same columns, order and units in both recordings. The neural trainer needs variation over time.

For a smoke test, create `make_levels.py` in the training folder. It repeats eight controls 16 times per row to give the predictor an obvious correlation. These artificial repetitions are not a performance benchmark.

```python
import numpy as np

for split, seed in (("train", 13), ("holdout", 29)):
    rng = np.random.default_rng(seed)
    rows = rng.random((256, 8))
    levels = np.tile(rows, (1, 16))
    np.savetxt(split + ".csv", levels, delimiter=",", fmt="%.7f")
```

```sh
python make_levels.py
python Packages/com.kibalab.andc/Tools~/train_vectors.py train.csv Levels.andc --test holdout.csv --bytes 32 --tolerance 0.002
```

Expect `Levels.andc` and `ANDV inputs=128` with `frames=256`. The reported estimate is a block body before fallback, not a complete packet.

`--bytes` sets the latent budget (4 to 200 in steps of 4), not the complete packet length. `--rank` accepts 4 to 128 in steps of 4. Use `--rotations` for unit xyzw groups or matched `.andcposes` files; tolerance then uses degrees.

Rotation training needs **at least two rotations per row**: 8 to 1,024 columns in groups of four, or two or more mapped joints in an `.andcposes` file. A rotation gives three model features, below the minimum latent width of four on its own. For a single joint, use a `Quaternion` field without training.

Choose **one** way to configure the field: [Data Profile in the Inspector](models.md#connect-vector-model) or the C# code below.

Copy `Levels.andc` into `Assets`. The `ANDV` header selects the `ANDCVectorModel` importer. In a `MonoBehaviour` with `using K13A.ANDC;` and `using UnityEngine;`, declare `public ANDCVectorModel levelsModel;`. Attach it to a GameObject, drag the asset to **Levels Model** in the Inspector and put the following code inside `Start()`:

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

Reuse `train.csv` and `holdout.csv` above. A linear predictor selects input channels and represents each output by a selected channel or a frequent value. Try this for repeated lighting cues. Compare smooth fades with the neural predictor on the same held-out recording.

```sh
python Packages/com.kibalab.andc/Tools~/train_vectors.py train.csv CueChannels.andc --method channels --test holdout.csv --bytes 36 --tolerance 0.002
```

Use 4–256 columns in [0,1], at least two training rows, CPU and `1/510 ≤ tolerance < 1/254`. Fitting samples up to 4,096 rows. The 8–132 B limit in multiples of four applies to the latent, not the full packet. This example selects 8 channels, uses 12 latent bytes and estimates **25 B** including the 13 B Compact/2 overhead. With no fixed fields, packing all 128 values takes 141 B.

Import `CueChannels.andc` and assign it to `public ANDCVectorModel cueModel;` in the same way. To use Compact/2 instead of the standard schema, replace the previous `Start()` body with the following code. Q8 changes numeric corrections only. All receivers must support [control 28](packets.md#numeric-corrections).

```csharp
var controls = new ANDCField("controls", FieldType.Float32Array, 128)
{
    policy = CompressionPolicy.ErrorBounded,
    tolerance = 0.002f,
    model = cueModel
};
var compact = ANDCSchema.BoundedCompact(DecoderTarget.Gpu, controls);
var sender = new ANDCStream(compact) { QuantizeCorrections = true };
```

## Compare profiles in Unity {#profile-analyzer}

Import the two numeric models. Outside Play Mode open **ANDC > Profile Analyzer**, select **Control Csv**, browse to `holdout.csv` and put `Levels` then `CueChannels` in **Models**. Set **Selection interval** to 30, **Max Error** to 0.002 and **Packet limit (B)** to 0. Enable **Quantize Corrections** and click **Analyze**.

On the 256 generated rows the analyzer accepted all updates without violations. Mean ANDC sizes were 25 B for CueChannels, 29 B for Levels, 25 B for the group and 106 B for Packed. **Packed** is the standard model-free encoder and can select a palette. The two learned predictors use Compact/2. This compares complete configurations, not the effect of the weights alone.

With up to four models the analyzer tests each one and, for two or more, the group. A limit of zero uses the maximum for each schema. The limit excludes optional framing. The ranking puts configurations without error violations first, then compares rejections, P99, maximum and mean bytes. Only accepted updates contribute to size statistics. Use **Export CSV** to separate packet, framing and reference bytes.

For Humanoid clips or `.andcposes`, compare models with the same rig and joint order. The test uses a fixed Hips position (0,1,0) and identity rotation. It does not measure root motion or rendering.

### Compare the bundled pose models {#compare-pose-models}

1. Outside Play Mode open **ANDC > Profile Analyzer**. Set **Source** to **Humanoid Clips**. Drag the root GameObject with a Humanoid Animator to **Rig** and add at least one nonempty Humanoid animation to **Clips**.
2. Set **Models (up to 4)** to three entries. Drag the main **Linear128**, **Extended128** and **Calibrated128** assets from the [package](models.md#choose-model). Set **Max Degrees** to 0.25 and **Packet limit (B)** to 0. Click **Analyze**.
3. Expand each model and the group. Check **Rejected / violations** for `0 / 0` before comparing **P95 / P99 / peak (B)**. The analyzer measures local rotations with fixed Hips, not hand or foot positions.

Unlike playback, analysis exports **every** mapped non-Hips bone. Use the exact 51-joint mapping, without eyes or jaw. If the recording has extra joints, use a matching test rig or train on that mapping. **Dance64** has no vector subasset and cannot enter this comparison.

## Learn a humanoid pose {#learn-a-humanoid-pose}

Export both recordings below into the same [training folder](#setup) where you run Python.

Use **ANDC > Export Training Poses** with a Humanoid Animator and representative clips. Save `train.andcposes` and export separate clips on the same rig to `holdout.andcposes`. Each `ANDP` row contains ordered, non-Hips local rotations. Hips and root motion are not learned.

```sh
python Packages/com.kibalab.andc/Tools~/train.py train.andcposes Performer.andc --test holdout.andcposes --packet-bytes 128 --corrections 1 --linear
```

This trains an adaptive `AND2` pose model. The 128 B budget is for the dedicated pose format, including its header and one reserved correction. It is not a Compact packet cap. Import `Performer.andc` to get an `ANDCModel` and its `VectorModel` subasset. Continue with [rig binding](poses.md).

- `--linear` fits a rotation basis without quadratic decoder terms. Omit it to compare the nonlinear model at the same budget.
- `--linear --calibrate` refines the basis and gains on CPU. Use a separate output and the same test set; additional training is not a guarantee of smaller packets.
- For the older `AND1` layout use `--latent 64` instead of the adaptive options. AND1 cannot use Compact.

Distribute the **same exported file** to receivers. An identically named model trained again can have different weights. Recreate streams and shader layouts after a change. Compare packet sizes, rejected frames and errors on new motion before replacing a deployed model.
