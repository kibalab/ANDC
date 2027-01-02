# ANDC bounded compression study

## Phase 0: controls

Baseline: b0552ee, Unity 2022.3.22f1 Windows Mono x64, i9-13900K
(affinity 0xff), DX11. Use the [lab setup](README.md) and the models
in [the motion comparison](ANDC.md). The extra Challenge and Blind
folders under Assets/Fixtures contain separate Humanoid FBXs not in
training. Run Fixture.ExportChallenge first. Reserve Fixture.ExportBlind
until decisions are frozen. Raw assets and generated files stay local.

BuildProbe.Run builds the Player. Invoke it with
`-batchmode -force-d3d11 -andcStudy <absolute Results directory> phase0`.
The final argument names two CSV files (summary and per-joint peaks).
Use `blind` for a final-only run. The Player samples the exported 51
rotations and identical synthetic Hips for each method (844 B raw).
Raw, FP16, uniform and smallest-three use standard ANDC framing with
lossless Hips. FP16 and uniform normalize after decoding. Compact includes
a compressed Hips rotation; all methods include actual packet overhead.
Measure calls after 32 warmups, excluding scene access. The CSV includes
P95/P99/max times, bytes, error tails, hand/foot reach, jitter, GC and
bit rates at 30/60/90/120 Hz. Jitter measures peak consecutive angle
on a static input. Model memory and hardware timings are separate tests.

| Holdout, 5,920 frames | Mean B | Max degrees | Above 0.25 deg | Median encode/decode us |
| --- | ---: | ---: | ---: | ---: |
| Raw | 869 | 0 | 0 | 2.7 / 2.1 |
| FP16 | 461 | .0432 | 0 | 4.7 / 4.9 |
| Uniform 12 | 359 | .0538 | 0 | 7.6 / 4.6 |
| Smallest three, bounded | 277 | .1189 | 0 | 18.7 / 4.3 |
| AND2 Adaptive128 | 124.09 | 1.5861 | 39,253 | 66.9 / 38.0 |
| Compact Adaptive128 | 121.76 | 1.5136 | 36,940 | 95.4 / 25.0 |
| Compact Linear128 | 121.44 | .7574 | 16,790 | 47.0 / 16.1 |

Linear128 also exceeded .25 degrees 3,520 times on 2,167 Challenge frames.
Synthetic stress sequences (240 frames each) include a static pose, slight
motion, independent finger bends and alternating cuts. Peaks for the latter
two were 54.91 and 171.35 degrees. Exclude failing controls from equal-bound
rankings. RateProbe.Run exercises CPU delta/bit packing, sparse blend
weights, flags, control levels, strings and random bytes (2,048 mixed
updates, 69.98% saved, no violations). Delta is intra-array, not inter-frame.
SZ3/ZFP are offline comparisons only, not package dependencies.

Decision: require a verified replacement for every outlier, with packed
and raw escapes for unseen poses. Report hard budget failures separately
from average size. Do not reuse the v1 correction cap as an error guarantee.

## Phase 1: bounded decode and escapes

Use BoundedPose with the original Linear128 weights. The separate compact/2
fingerprint and explicit control byte distinguish this from compact/1.
Re-decode the encoded latent, correct every failing joint, and check its
actual result with a 0.00025 degree margin. Fall back to smallest-three or
raw if necessary. No budget may weaken the requested bound. The Windows
Player tested truncation, CRC, invalid control after CRC resealing, invalid
inputs, shifted buffers, schema mismatch and atomicity (phase1checks).

| Input | Mean / P95 / max B | Mean / peak degrees | Median us, write/read |
| --- | ---: | ---: | ---: |
| Holdout | 133.84 / 167 / 211 | .08442 / .24975 | 49.3 / 16.7 |
| Challenge | 128.86 / 155 / 183 | .0764 / .24974 | 48.1 / 16.4 |
| Finger stress | 256 / 256 / 256 | .04133 / .06935 | 71.5 / 4.9 |

Zero violations across 9,047 frames. 2,614 holdout frames exceed 128 B.
Decision: keep verification, reduce the 4 B per correction before trying
other model widths. These CPU numbers are not a GPU guarantee.

## Phase 2: sparse and masked residuals

Encode sorted joint index + 10-bit correction (3 bits per axis, 1 scale bit).
Verify with actual token decoding. Promote to 26-bit corrections if needed.
Choose the joint mask only when its cost including padding is strictly lower
than including the six-bit indices. At 51 joints that means 11 or more
corrections. Duplicate, unordered, invalid, truncated and noncanonical mask
tails are rejected by the CPU decoder.

| Input | Mean / P95 / max B | Mean / peak degrees | Median us, write/read |
| --- | ---: | ---: | ---: |
| Holdout | 127.98 / 144 / 158 | .08742 / .24975 | 49.2 / 16.6 |
| Challenge | 125.59 / 139 / 149 | .07813 / .24974 | 48.2 / 16.4 |

Decision: keep both widths and the mask. 1,886 holdout frames exceed
128 B; the average fits but 84.84% saved is below 85%. Try a different
latent width on the same weights; do not assume a smaller latent reduces
the packet after corrections.

## Phase 3: latent selection

Same weights, four width schedules. Profile 0 preserves the model; 1
subtracts one bit in the final eight groups, 2 subtracts one everywhere,
3 adds one everywhere. Clamp each to 2..12. Alternate schedules use
byte-aligned payloads. Adaptive estimates linear-model RMS using per-group
quantizer variance and decoder column energy. It selects once, then
verifies; it does not predict the error bound itself.

| Holdout | Mean / P95 / max B | Above 128 B | Mean degrees | Median us, write/read |
| --- | ---: | ---: | ---: | ---: |
| Standard | 127.98 / 144 / 158 | 1886 | .08742 | 49.3 / 16.6 |
| Compact | 128.42 / 154 / 214 | 2166 | .09813 | 49.9 / 16.8 |
| Lean | 138.66 / 161 / 243 | 4404 | .10335 | 53.1 / 17.8 |
| Fine | 134.52 / 135 / 141 | 5920 | .05072 | 48.1 / 16.4 |
| Smallest | 124.54 / 135 / 141 | 1679 | .09294 | 120.2 / 16.7 |
| Adaptive | 126.13 / 135 / 145 | 1941 | .08291 | 49.4 / 16.3 |

Adaptive Challenge: 123.58 B, peak .24975 degrees. Zero violations in
the full study. Select Adaptive by default for bounded linear models.
FitBudget tries Standard then other feasible profiles until one fits,
without exceeding the supplied budget. Smallest searches all four,
including costly cases, and is not the real-time default. Neither means
every frame fits. Continue with non-pose policies separately.

## Phase 4: non-pose fields

Tested 1,024 frames each with Cpu and Gpu schemas on the CPU reader:
mean 232.84 B from 520 B. No violations for near-zero relative gain,
Euclidean points, RGBA, Frobenius matrix error or the lossless matrix
path. The TRS shape is optional and used only on exact reassembly on
the sender. Shear used all 16 floats. Also verified 128 bounded neural
numeric frames, including out-of-range data, and the original mixed
2,048-frame control (69.98% saved). Portable rejects the new metrics
because its independent writer does not implement their checks.

Decision: preserve legacy scalar semantics by default. Test actual shader
and VM paths separately; schema choice alone does not exercise either.

## Phase 5: runtime

Windows x64 Mono, phase5kernel, 2,048 samples after 64 warmups.
Bounded Linear128 median/P95: encode 49.5/73.7 us, decode 16.4/25.2 us;
zero managed allocation inside the measured calls. Median passes 60/20 us,
P95 does not. The original compact/1 path measured 46.7/16.2 us median.
The 92x153 / 153x92 dense kernels measured 8.7/8.9 us packed FP32,
117.0/120.3 us System.Numerics.Vector (hardware acceleration false),
12.9/12.6 us scalar INT8 (symmetric row scales and per-input scale).
These last two are microbenchmarks on a fixed sinusoid, not motion error
tests. Keep packed FP32 on this target. No plugin dependency.

Run the [GPU benchmark](ANDC.md) with BoundedLinear128.gpu and
StressLinear128.gpu from the same -andcBenchmark invocation. D3D11
timestamps, 256 rows of 51 independent rotations, median/P95 in us:

| GPU | Original Linear128 | Bounded Adaptive | Mixed profiles and stress |
| --- | ---: | ---: | ---: |
| Intel UHD 770 | 248.42 / 249.95 | 270.21 / 271.65 | 291.74 / 292.85 |
| RTX 4090 | 4.74 / 4.86 | 5.12 / 5.24 | 5.86 / 5.89 |

Maximum component difference from the CPU reference 2.98e-7. Measures the
decoder shader only, excluding transfers, CRC and skinning. The
0.3 ms normal target passed, not the .2 ms stretch goal. Unity Player
also exercised animator rebind, numeric inference/escapes and CRC.

Decision: retain opt-in bounded decoding, not a default format migration.
Evaluate entropy, learned corrections and loss changes offline before
enlarging the decoder or adding dependencies.

## Phase 6: experimental gate

All new research code is outside the packages. Use Python 3.10 with
NumPy and CPU PyTorch, the previously generated Linear128.andc and
the training, holdout and Challenge splits. The benchmark exports
length-prefixed packets for each split. From the repo root:

```powershell
python Validation~/entropy.py
python Validation~/motion_study.py
python Validation~/latent_ans.py
python -m pip install --target Validation~/Results/offline --only-binary=:all: --no-deps zfpy==1.0.1 pysz==1.1.0
python Validation~/motion_study.py --external
python Validation~/fit_trial.py
```

Only the external comparison needs those two Windows wheels. The fit
script writes Trial92 and Trial84 in the ignored Generated folder;
rebuild and run the study with label `trial`. No trial is distributed.
Reserve `blind` for after model selection.

| Holdout experiment | Mean B | Decision |
| --- | ---: | --- |
| Adaptive control | 126.125 | Keep |
| Huffman, Rice k=6, static and position rANS on packed bytes | 127.125 | All chose raw plus mode |
| Static Gaussian rANS on latent symbols | 126.053 | Skip |
| Learned Gaussian rANS on latent symbols | 125.948 | Skip |
| Three-stage uniform corrections | 126.502 | Skip |
| Three-stage RVQ corrections | 126.073 | Skip |
| Fine-tune 92 latents | 130.674 | Skip |
| Fine-tune 84 latents | 215.555 | Skip |
| ZFP fixed accuracy | 293.71 | Offline control only |
| SZ3 absolute error | 353.58 | Offline control only |

Keep the 32 B prefix, fixed Hips and CRC cost. Byte entropy counts one
selector byte and two extra length bytes if compressed. Latent rANS
assumes a free reserved selector, a four-byte state and shared frequency
tables, hence an optimistic result. The 417-parameter network learns
per-lane scales from the training split, not the eval split. Decoded
symbols matched exactly. Savings were below 0.2 B/frame even ignoring
the sequential decode and table storage. Do not replace random access.

Uniform and RVQ replace only the correction tail, using a six-bit joint
ID, two bits for the stage count and six bits per stage, zero meaning raw
xyzw. Round-trip each bitstream; verify the final quaternion, not just
the codebook distance. RVQ needs 2,304 B of shared FP32 centroids; 4,704
of 4,708 residuals fit in one stage and four required two. A saving of
0.052 B/frame does not justify a second shader path. These experiments
reuse v2 packet prefixes and account for CRC size, not new wire formats.

The loss trial uses an estimated rate, normalized squared angular error,
squared excess and a width cost. Width is fixed during each run; the
cost compares configurations, not a gradient. 400 Adam updates on train
only. Challenge means: 123.575 B unchanged, 127.28 B tuned, 194.63 B
reduced. Corrections erased the narrower model's theoretical savings.

SZ3 and ZFP operate on 153 projected float components independently per
pose, at .24975 degrees in radians divided by sqrt(3). No .25 degree
violations on either set. Holdout maxima .229 and .080 degrees, median
Python/native calls ~96/16 and ~4/4 us respectively. Includes library
headers and 32 B outer cost, excludes projecting and reconstructing
rotations. Not equivalent CPU timings to the full Unity benchmark.

## Final gate

Freeze Adaptive with the original Linear128 weights. Export Blind (three
additional clips) only now. Run the Player with labels `blind` and
`limits`. The latter writes its results to the Player log. The budget
checks use fully independent frames and verify every accepted decode.
All counts refer to codec calls, not network loss.

| Input | Frames | Adaptive min / mean / max B | Mean / peak deg | Adaptive at 128 B | FitBudget at 128 B |
| --- | ---: | ---: | ---: | ---: | ---: |
| Holdout | 5,920 | 117 / 126.125 / 145 | .08291 / .24975 | 3,979 | 4,241 |
| Challenge | 2,167 | 117 / 123.575 / 141 | .07684 / .24975 | 1,677 | 1,756 |
| Blind | 2,355 | 117 / 118.363 / 127 | .07092 / .24952 | 2,355 | 2,355 |

At .25 degrees, full-buffer Adaptive: 10,442 frames, 123.845 B
weighted mean (85.33% smaller than 844 B), 59.45 kbps at 60 Hz excluding
transport, .07895 degree mean, zero violations, zero steady managed
allocation in the measured loop. Blind median 47.3/16.0 us; P95 66.3/21.0 us.
Mean / worst hand and foot endpoint distance on Blind: 1.15 / 4.40 mm.
Hips used a synthetic transform. Blind compact/1 Linear128 had 45 joint
errors over .25 degrees. Separate synthetic stress reached 256 B, not 145.

At .1 degrees Adaptive averaged 144.924, 140.732 and 134.717 B
respectively. Peaks were below .1; FitBudget accepted only 25, 11 and
89 frames at 128 B. Reject the 112 B stretch target for this setup.
Provision MaxPacketSize for all valid inputs; a 128 B mean is not a
reservation. No model or thresholds changed after opening Blind.

Regression runs: Verify.Run (21 original models plus two local trials),
ComparePose.Run (10 adaptive controls), VerifyVectors.Run,
VerifyVectors.Linear, Windows Mono Player, two hardware DX11 adapters
and the integration checks above. Reproducible measurements require
local clips and generated models. No automatic release, remote upload,
mobile, IL2CPP or live network testing.

## Linear calibration

### Optional Compact/2 predictor selection

Run `ModelSelectionProbe.Run` after preparing Linear128, Extended128 and
Calibrated128 in that order. Supply Challenge, Blind, and optionally the
additional motion described below. Every candidate has the same 51 joints,
Adaptive search and .25 degree cap. Receivers register models in reverse order.
The test checks every CPU result, samples GPU rotations, measures only the
sender encode call and checks zero steady-state allocations for encode/decode.
It checks every exact selection against all three independent encoders.

Unity 2022.3.22f1 Editor, D3D11. Values are **mean B / peak B** with no cap.

| Split | Linear128 | Best of three each frame | Reselect every 30 |
| --- | --- | --- | --- |
| Challenge | 123.57 / 141 | 118.31 / 125 | 119.32 / 131 |
| Blind | 118.36 / 127 | 117.68 / 120 | 118.22 / 127 |
| Additional motion | 146.34 / 181 | 140.45 / 158 | 142.59 / 192 |

On the additional motion, mean encode times were 61.42, 184.66 and
66.01 us, respectively. The interval trades optimality for time and can
increase peak size. Passing **160 B** to the encoder forces a new search
if the last winner cannot fit. With the 30-frame interval, accepted packets
changed from 6,125 to 6,179 of 6,179; mean 142.31 B, peak 159 B, 66.83 us.
Both approaches accepted every Challenge and Blind frame at this cap.
Packet sizes include ANDC framing only. Reusing the winner requires no
receiver history. Fit and quality on other productions are not guaranteed.

### GPU cost of selecting a predictor

Run `ModelSelectionProbe.ExportGpu` with the same models and Challenge split.
Build [GpuCost.cpp](GpuCost.cpp) as in [the benchmark instructions](ANDC.md).
Pass `SingleLinear128.gpu` for the reference shader from `db4012c`, then the
same file and `SelectedLinear128.gpu` for the current shader. Both fixtures
sample the same 256 poses. The second uses the shortest packet per pose
across Linear128, Extended128 and Calibrated128. The reference shader does
not understand a model atlas.

```powershell
& './Validation~/Results/GpuCost.exe' 'Packages/com.kibalab.andc/Shaders/ANDCData.cginc' 'Validation~/Results/SingleLinear128.gpu' 'Validation~/Results/SelectedLinear128.gpu'
```

Windows D3D11 timestamps, median / p95 microseconds per draw of 256 x 51
joint rotations. These measure decoding, not transfer, validation, skinning
or rendering an avatar.

| Device | Reference, single | Current, single | Current, mixed |
| --- | ---: | ---: | ---: |
| RTX 4090 | 5.11 / 5.12 | 5.12 / 5.25 | 5.86 / 5.89 |
| UHD Graphics 770 | 269.32 / 270.98 | 270.34 / 271.64 | 293.39 / 294.70 |

Maximum absolute difference from the CPU reference was 2.09e-7 per
quaternion component. Single-model median times differed by less than
0.4%. Mixed packets cost about 14% and 9% more than current single-model
packets, respectively. This includes the change in packet contents as
well as the lookup; it does not isolate lookup time.

### Shader integration checks

In the Windows validation project run `Verify.Run`, `VerifyVectors.Run`,
`VerifyVectors.JointFallback`, `VerifyVectors.Corrections` and
`ModelSelectionProbe.Run` on D3D11. The original model test ran 26 models
on the test and holdout splits. All checks passed. The TSMP adapter's
`PaletteProbe.Run` also passed after caching the three header words.
Expanding the external word reader repeatedly for both schema lookup and
validation had crashed UnityShaderCompiler on the palette and field paths.

For a cross-package check, use the TSMP adapter's `NumericBenchmark.Run`
and `NumericGpuProbe.Run` with the synthetic Lights model. Enable
`Quantize Corrections` on the sender's numeric model only after updating
the CPU and shader readers. On 1,200 updates, **including TSMP NetworkFrame
overhead**, Compact/2 mean / p99 / maximum bytes changed from
61.64 / 173 / 173 to 59.47 / 105 / 173. The maximum absolute error changed
from .0019858 to .0019997 at a .002 limit. In the Luma4 shader loopback
frame 25 went from 173 to 99 B while frame 100 still needed 173 B. Both
decoded within tolerance. Provision for the peak, not the mean.

For the Android compile check, use a validation project with Android Build
Support and a local reference to the package. Run the following with
`$lab` set to the absolute project path. The probe restores the graphics
API selection after building.

```powershell
& $unity -batchmode -quit -buildTarget Android -projectPath $lab -executeMethod MobileShaderProbe.Run -logFile "$lab/Logs/mobile.log" | Out-Null
```

By default this builds ANDCRead and ANDCDecode. To check integration,
install the adapter, Core and Luma4 in the same project. Append
`-andcExtraShaders` and one comma-separated argument with these paths:

```text
Packages/com.kibalab.tsmp.compression.andc/Shaders/ValidatePose.shader
Packages/com.kibalab.tsmp.compression.andc/Shaders/PosePalette.shader
Packages/com.kibalab.tsmp.core/Shaders/TSMPShaderChannel.shader
Packages/com.kibalab.tsmp.core/Shaders/TSMPHumanoidSkinPalette.shader
Packages/com.kibalab.tsmp.core/Shaders/TSMPHumanoidPosePalette.shader
Packages/com.kibalab.tsmp.codec.luma4/Runtime/Shaders/TSMPPrepareLuma4Calibration.shader
Packages/com.kibalab.tsmp.codec.luma4/Runtime/Shaders/TSMPDecodeLuma4Bytes.shader
```

Unity 2022.3.6f1 (the installed editor with Android Build Support)
successfully built both nine-shader bundles: Vulkan 220,963 B and OpenGL
ES 3 129,765 B. The compiler warned about signed/unsigned conversion in
Publish Shader Channel and possible uninitialized values in Luma4Block
and SampleBlockLuma. This checks shader compilation only, not an APK,
on-device decoding, graphics driver compatibility or Quest performance.

### Player replay on a device

Run `ModelSelectionProbe.ExportGpu` on the desktop first. Use the same
`Results/SingleLinear128.gpu` and `Results/SelectedLinear128.gpu` files
on both platforms. These test inputs contain model and motion data; only
build with fixtures you are entitled to use, and do not publish the player.
Use a disposable copy of the validation project for a different Unity
version. Reference the package under test, not a previously installed build.

```powershell
& $unity -batchmode -quit -buildTarget Win64 -projectPath $lab -executeMethod BuildPoseReplay.Run -logFile "$lab/Logs/build-replay.log" | Out-Null
& "$lab/Results/PoseReplay/PoseReplay.exe" -force-d3d11 -screen-fullscreen 0 -logFile "$lab/Logs/replay.log" | Out-Null
```

For a physical Android device, configure Android Build Support with SDK,
NDK and OpenJDK in Unity, select the intended graphics API in the test
project and build with `-buildTarget Android` instead. This is a standalone
ARM64 IL2CPP development probe, not a VRChat world or an XR frame test.
Install the resulting APK only on a test device authorized for debugging.

```powershell
adb devices -l
adb -s $serial install -r "$lab/Results/PoseReplay/PoseReplay.apk"
adb -s $serial logcat -v threadtime -s Unity
```

Start the app from a second terminal with
`adb -s $serial shell monkey -p com.kibalab.andc.replay -c android.intent.category.LAUNCHER 1`.
Check the current run's device, GPU and API in the log, both fixture
summaries, then `ANDC REPLAY PASS`. A missing or different backend is not
a pass for the intended API. Every frame compares all 256 x 51 rotations
to the CPU fixture with a strict component error below 1e-5.

After 16 warmups per fixture, the probe reports median / p95 microseconds
across 64 frames. `gpuUs` uses valid GPU samples only; insufficient samples
are reported as unavailable. `readbackRoundTripUs` includes a blocking
readback, CPU submission and GPU synchronization. Never substitute it for
GPU time. On Windows D3D11 (2022.3.22f1, RTX 4090) the maximum component
deltas were 2.086e-7 and 1.788e-7 respectively. The Unity GPU recorder
returned no usable samples; the separate D3D11 timestamp test above is the
GPU timing reference. Windows D3D11 reproduced both deltas on 2022.3.39f1.
Forcing Vulkan on this Windows host exited during graphics initialization
on both editor versions before the replay started. The Android shader
replay pass compiled for Vulkan and ES 3. The APK build stopped at SDK
discovery and no headset was attached. No device runtime result is claimed.

### Additional generalization check

Run `Fixture.Generalization` in the validation project with the three generated
models below, the original 51-joint rig and an independent Humanoid animation
at `Assets/Fixtures/Generalization.anim`. The clip is not included. This writes
`Results/generalization.csv` and `Results/generalization-bones.csv`. Do not
replace an evaluation clip with training data. Run all three models against
the same joint order, animation and rate. Hips are synthetic.

Unity 2022.3.22f1 Editor, D3D11, a separate local dance animation at 30 Hz
(6,179 poses). The export samples before the clip end. Neither this motion
nor its retargeted rotations were used for fitting these weights. This is
one additional sequence, not a general claim about live performers.

| Model / preset | Mean / p99 / max B | Mean / max angle (degrees) | Mean hand/foot error (mm) | Median encode / decode us |
| --- | --- | --- | ---: | --- |
| Linear128 Adaptive .25 | 146.34 / 159 / 181 | .08049 / .24974 | 1.387 | 60.9 / 19.7 |
| Extended128 Adaptive .25 | 141.31 / 158 / 166 | .08534 / .24975 | 1.414 | 63.3 / 20.2 |
| Calibrated128 Adaptive .25 | 161.37 / 208 / 228 | .07046 / .24974 | .886 | 62.3 / 20.1 |
| Linear128 Standard .20 | 177.95 / 218 / 247 | .07231 / .19975 | 1.085 | 65.3 / 21.3 |
| Extended128 Standard .20 | 158.17 / 212 / 237 | .07663 / .19975 | 1.202 | 61.9 / 20.3 |
| Calibrated128 Standard .20 | 188.53 / 235 / 252 | .06410 / .19975 | .933 | 67.0 / 21.8 |
| Calibrated128 Adaptive .20 | 168.91 / 215 / 231 | .05982 / .19975 | .811 | 63.6 / 20.5 |

All 12 combinations of the two searches and limits passed the angle checks and
allocated zero managed bytes in the timed loop. Calibrated128 improved endpoint
accuracy, but increased the packet tail. Standard did not consistently beat
Adaptive. Do not assume 160 B is a guaranteed capacity or use the earlier
calibration ranking to choose a model for a different production.

### Training sets

The first calibration run used the same 6,770 poses as Linear128. Although
the 820-frame development clip improved in Standard, the Adaptive 0.25
mean packet on the three original evaluation sets increased from 123.845
to 129.069 B with little angular improvement. This candidate was rejected.

The next run added **the former Holdout** to training (6,770 + 5,920 =
12,690 frames). Holdout no longer counts as an evaluation set. Compare
only Challenge (2,167 frames) and Blind (2,355), totaling 4,522 frames or
230,622 non-Hips rotations. Neither contributed to fitting. Both sets
have already been inspected in prior experiments; this is a regression
comparison, not a fresh blind study. Do not compare these means directly
with the original 10,442-frame mean. Keep `test.andcposes` for development.

### Reproduce

Use the fixtures from this lab, the existing Linear128 baseline and
the same 51-joint layout. From the implementation repository root:

```powershell
$lab = (Resolve-Path 'Validation~').Path
$trainer = 'Packages/com.kibalab.andc/Tools~/train.py'
$options = @('--extra-poses', "$lab/Results/holdout.andcposes", '--test', "$lab/Results/test.andcposes", '--packet-bytes', '128', '--corrections', '1', '--linear')
python $trainer "$lab/Results/train.andcposes" "$lab/Assets/Generated/Extended128.andc" @options
python $trainer "$lab/Results/train.andcposes" "$lab/Assets/Generated/Calibrated128.andc" @options --calibrate
```

Import and run `BuildProbe.Run`, then execute:

```powershell
& "$lab/Results/Player/ANDC.exe" -batchmode -force-d3d11 -logFile "$lab/Results/calibration.log" -andcStudy "$lab/Results" calibration
python -B -m unittest discover -s Validation~ -p 'test_*.py'
```

`calibration.csv` and `calibration-bones.csv` contain per-set results.
All three models use 92 coefficients. Extended128 isolates the effect of
adding clips. Calibrated128 also changes the allocation floor to 0.001 and
importance exponent to 0.7. It trains gains and rotations within each
shared-exponent block, using a Cayley transform of a skew-symmetric
matrix. The inverse rotation and reciprocal gains are folded into the
decoder. The retained subspace does not change when the gains and
rotations change. The objective minimizes a proxy for quantization noise:
the log of mean summed squared block demand times decoder column energy,
with a penalty on log-gain shifts. This is not a bound. The normal
Compact/2 verification and fallback still decide which bytes to send.

### Windows x64 Mono results

Unity 2022.3.22f1, D3D11. Frame-weighted means over Challenge and Blind.
Maximum angle is across both sets. The last column counts complete packets
larger than 128 B, not transport loss. All runs used full output buffers.

| Model | Search | Bound (deg) | Mean / max (deg) | Mean reach (mm) | Mean B | >128 B |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Linear128 | Adaptive | .25 | .073758 / .249745 | 1.269 | 120.860 | 490 |
| Extended128 | Adaptive | .25 | .066940 / .249738 | 1.178 | 119.016 | 5 |
| Calibrated128 | Adaptive | .25 | .067426 / .249717 | 1.050 | 118.486 | 0 |
| Calibrated128 | Adaptive | .20 | .062191 / .199746 | .971 | 120.008 | 17 |
| Linear128 | Standard | .20 | .065166 / .199746 | 1.148 | 125.649 | 584 |
| Extended128 | Standard | .20 | .058376 / .199746 | 1.074 | 123.624 | 227 |
| Calibrated128 | Standard | .20 | .051681 / .199728 | .917 | 122.356 | 17 |
| Calibrated128 | Standard | .15 | .049490 / .149748 | .858 | 124.008 | 379 |

At fixed Standard / .20, the new model reduces angular MAE by 20.7%
relative to Linear128 and 11.5% relative to Extended128. Against the
original Adaptive / .25 configuration, the new Standard / .20 combination
reduces MAE by 29.9% at 1.24% more bytes. P95 angular error went from
.17419 to .13256 degrees on Challenge and .15723 to .10921 on Blind.
The .20 candidate peaked at 132 B on the two motion sets and 256 B on
separate synthetic stress. All bounded runs checked actual angular limits,
including Hips. No measured calls allocated managed memory.

In a separate 30-second 60 Hz development-clip loopback, the original and
calibrated presets both decoded 1,802 of 1,802 frames with zero bound
violations. Mean errors including Hips were .077 and .063 degrees.
The runs sampled wall-clock playback separately and do not measure network
loss or application latency.

## Hard packet limits

Use the original 6,770-frame training capture only. The 820-frame development
clip is for reporting. Do not substitute a model trained using Holdout.

```powershell
$lab = (Resolve-Path 'Validation~').Path
$trainer = (Resolve-Path 'Packages/com.kibalab.andc/Tools~/train.py').Path
$unity = 'C:\Program Files\Unity\Hub\Editor\2022.3.22f1\Editor\Unity.exe'
python -B $trainer "$lab/Results/train.andcposes" "$lab/Assets/Generated/Budget128.andc" --linear --packet-bytes 128 --budget-angle 0.25 --test "$lab/Results/test.andcposes"
& $unity -batchmode -quit -force-d3d11 -projectPath $lab -executeMethod BuildProbe.Run -logFile "$lab/Results/budget-build.log" | Out-Null
& "$lab/Results/Player/ANDC.exe" -batchmode -force-d3d11 -logFile "$lab/Results/budget-final.log" -andcStudy "$lab/Results" budget | Out-Null
```

The Player requires Linear128, the fixture rig, and the three evaluation
captures. Include Budget128 in Assets/Generated before building to run both
models. The older `limits` label counts full-buffer Adaptive packets at most
128 bytes long. The `budget` label actually passes 128 to TryEncode. It
asserts that a successful Adaptive full-buffer packet of at most 128 B
still fits, and that FitBudget accepts every frame that fits any fixed
profile. Failed calls must leave the output unchanged. CPU and D3D11
readers check successful Adaptive and FitBudget packets in reverse order.

Unity 2022.3.22f1 Windows x64 Mono, i9-13900K, RTX 4090, 51 non-Hips
joints at 0.25 degrees. Encode timings in microseconds cover all 10,442
attempts after 256 warmups per row. They exclude frame setup, reference
comparisons, decoding and rendering. No managed allocations in timed calls.

| Model / search | Holdout | Challenge | Blind | Accepted | Mean / P95 / P99 us |
|---|---:|---:|---:|---:|---:|
| Original Linear128 Adaptive | 3979 | 1677 | 2355 | 8011 | 50.26 / 68.40 / 92.50 |
| Original Linear128 FitBudget | 4241 | 1756 | 2355 | 8352 | 80.47 / 158.50 / 177.40 |
| Linear128 Adaptive | 4032 | 1688 | 2355 | 8075 | 50.54 / 69.10 / 94.50 |
| Linear128 FitBudget | 4740 | 1833 | 2355 | 8928 | 78.03 / 171.50 / 191.80 |
| Budget128 Adaptive | 4111 | 1823 | 2354 | 8288 | 61.27 / 67.10 / 89.90 |
| Budget128 FitBudget | 4689 | 1930 | 2355 | 8974 | 76.70 / 171.00 / 192.40 |

Baseline: eee414f. Runtime: 5b7c28d. Trainer: 2914a22. Timing is a
single run per build, not evidence of a speedup. FitBudget adds tail
cost. Maximum CPU and shader errors were below 0.24975 degrees. No
new GPU token, decoder mode or reference frame is required. The unchanged
Linear128 full-buffer Adaptive total is 1,293,191 B; Budget128 uses
1,296,080 B. Budget128 is optional: it loses 51 fits on Holdout compared
to the revised Linear128 FitBudget. The sets have been used for evaluation
during development and are not a fresh generalization test.

## Joint fallback in a synchronized crowd

Baseline: `1b691ad`. Unity 2022.3.22f1 Windows Mono x64, DX11, RTX 4090,
i9-13900K. Replay the same local Eku rig and MMD clip at times `i/30`
for `i = 0..6179` with the same Eku128 model, Adaptive search and .25
degree limit. Count the 6 B TSMP compression wrapper in each pose.
Check the CPU decoder and the shared GPU pose texture against the source
Hips and 50 local rotations on every frame.

| Per pose | Whole-array fallback | Joint fallback |
| --- | ---: | ---: |
| Min / mean B | 132 / 151.04 | 132 / 148.83 |
| P95 / P99 / max B | 160 / 257 / 257 | 157 / 164 / 176 |
| Total B | 933,412 | 919,779 |
| Whole-array packed frames | 141 | 0 |
| Mean B on those 141 frames | 257 | 160.31 |
| Mean CPU angle, degrees | .080316 | .081336 |
| Mean CPU angle on those 141 frames | .039649 | .084344 |
| Max CPU / GPU angle, degrees | .249750 / .249745 | .249750 / .249745 |

All 141 exceptions used one absolute rotation (Spine). The other 6,039
packets matched byte for byte. Hips position error was zero on both paths.
The improvement is in the size tail, not in mean accuracy. To check the
format without the local MMD assets, run `VerifyVectors.JointFallback`
in the validation project with the Linear128 and holdout fixtures.

Luma4 at 1920x1080, 8 px blocks provides 15,480 B per payload. Separate
IDs send the same frame in phase, with no inter-avatar deduplication.
The required bytes are `8 + avatars * (17 + poseBytes)`. The peak limit
therefore changes from 56 to 80. With rendering enabled, the shared
GPU skinning path updates 17 mesh parts per rig. Trace one root matrix
per rig through the following render frame and check all parts at the end.

| Test | Before | After |
| --- | ---: | ---: |
| 57 rigs, frames 5640..5759 | 6,819 / 6,840 | 6,840 / 6,840 |
| 80 rigs, two runs of 3,090 frames | not run | 494,400 / 494,400 |
| 81 rigs, frames 5640..5759 | not run | 9,719 / 9,720 |

At frame 5700, 80 rigs need 15,448 B; 81 need 15,641 B, so one update
was deferred. At 80 rigs, the uncapped local loop averaged 43.05 fps
and three intervals exceeded 33.33 ms. This is a packet capacity and
local playback test, not a sustained 60 fps or network guarantee.
