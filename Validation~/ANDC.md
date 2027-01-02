# ANDC validation

Unity 2022.3.22f1, Windows x64 Mono, Direct3D 11, Core i9-13900K and
GeForce RTX 4090, with a separate Intel UHD 770 shader test below.
These are single-machine observations, not guaranteed
performance. B means bytes. Savings = 1 - total ANDC bytes / total source
value bytes. Includes ANDC framing, not TSMP framing, transport, shader cost
or the pre-shared schema/model. Inputs below are synthetic except the
held-out motion. The private rig, motion, generated models, third-party SDKs
and build artifacts are not in Git.

## Measurements

### Optional Compact/2 numeric corrections

`VerifyVectors.Corrections` in Unity 2022.3.22f1 Windows Editor, D3D11. Use the
same Lights.andc and 1,200 updates per row and mode. Add alternating ±.008,
clamped to [0,1], at indices (13 * frame + 37 * k) modulo 128. These are
synthetic changes, not a recording. Mean packet bytes include ANDC framing.

| Changed channels | Original B | Quantized B | Mean absolute error before / after | Encode us before / after | Decode us before / after |
| ---: | ---: | ---: | --- | --- | --- |
| 0 | 29.64 | 27.47 | .000108 / .000103 | 6.71 / 6.09 | 4.09 / 3.77 |
| 1 | 35.44 | 29.47 | .000180 / .000183 | 6.74 / 6.60 | 4.14 / 4.06 |
| 4 | 52.85 | 35.48 | .000327 / .000352 | 6.69 / 6.84 | 4.06 / 4.11 |
| 12 | 99.34 | 51.40 | .000429 / .000513 | 7.36 / 7.87 | 4.62 / 4.63 |
| 24 | 141.00 | 75.15 | .000982 / .000531 | 12.90 / 7.97 | 3.47 / 4.56 |

Peak size stayed at 141 B. No .002 bound failures, including sampled GPU
outputs; worst sampled CPU/GPU difference 1.192e-7. The first 20 calls
are excluded from CPU timing and allocation checks. Peak size, CPU time and
mean accuracy need separate evaluation. Additional fixtures check 128, 256,
257 and 1,024 components, exact and insufficient budgets, out-of-range
fallback, and malformed records with valid checksums on both readers.

### Standard packet fixtures

| Unity Player workload | Source B | Packet B | Saved | Encode / decode (microseconds) |
| --- | ---: | ---: | ---: | ---: |
| 32 scalar flags + 16 bounded levels | 96 | 42 | 56.25% | 1.00 / 0.73 |
| 52 rotations + 52 weights + position, level, flag (Cpu) | 1,057 | 297 | 71.90% | 21.05 / 4.73 |
| 128 lighting channels, 1,200 updates, Gpu profile | 512 | 37 / 41.64 / 153 | 91.87% | 7.61 / 3.62 |
| Mixed fields, 2,048 updates, Cpu | 5,116 average | 1,465 / 1,535.62 / 1,615 | 69.98% | 39.93 / 11.84 |
| 340 B budget with neural and adjustable arrays, 4,096 updates | 1,540 | 337 | 78.12% | 25.65 / 7.55 |

Timing columns are C# only, even when targeting Gpu or Portable. Single
sizes are constant in the fixture; triples give min / mean / max. The
lighting holdout includes a changed channel every 25th frame and a
different waveform every 100th. Neural mode was chosen in 1,153/1,200,
with 47 other blocks. Mean absolute error 0.000108, max 0.001986, bound
0.002. CPU vs sampled GPU maximum component difference 1.192e-7.

For the mixed fixture, min / overall / max savings were 62.13 / 69.98 /
72.20%. Fields used packed flags, delta-coded integers, raw random bytes,
8-bit levels, sparse weights and repeated UTF-8 text compressed by LZ4.
All 262,144 level samples met the 0.002 absolute bound; all exact fields
matched. One separate 20-byte budget was deliberately rejected. An isolated
bool is 1 B before vs 21 B after. Neither entropy nor framing is free.

On the 340 B budget case in the same Editor, average encode time fell from
145.87 to 36.20 microseconds after reusing non-adjustable columns during
budget fitting. Both runs yielded 337 B on all 4,096 updates. This 4.03x
improvement is specific to retries with a neural block.

**Continuous CPU test:** 30,000 mixed updates after 128 warmups, standalone
Mono Player, 300 B limit, 289.31 B average. Source writes through successful
decode and ID checks: median 21.30, p95 35.20, p99 56.80, peak 188.40
microseconds, zero managed bytes on the measured thread. Every 97th iteration
also tried a corrupted copy first: 310 rejections, no partial change to the
last frame. No lighting-bound violations. This runs as a tight loop; it is not
a video FPS, network loss or end-to-end latency test.

## Full pose comparison

`ComparePose.Run` samples real Hips local position and rotation plus 51
local joint rotations from the held-out clips at 30 Hz. The 844 B source
is identical for both encoders. Each pair uses one imported AND2 model,
the same weights, joint order, 1.5 degree correction trigger and number
of slots. Includes the actual packet length, including fingerprint and
Compact CRC, not TSMP overhead or model distribution. We used this split
to evaluate algorithm variants; it is separate from training but not an
untouched final test of generalization.

All 59,200 pairs (10 models × 5,920 poses) decoded. Each Compact packet
was smaller. No frame regressed on mean or peak joint angle within
the measurement tolerances (0.0001 degree on the sum, 0.00001 on peak).
These are reconstruction results, **not** video or network loss rates.
Sizes are min / mean / max, savings are min / overall / max. Angular
columns give AND2 / ANDC Compact in degrees; the final column counts
joint samples above 1 degree out of 301,920 per model as percentages.

| Model | AND2 B | Compact B | Compact saved % | Mean | P95 | Worst | Above 1 degree % |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Adaptive64 | 64 / 64.00 / 64 | 61 / 62.00 / 63 | 92.54 / 92.65 / 92.77 | 3.82262 / 3.75732 | 9.72863 / 9.63243 | 40.42631 / 40.11951 | 84.325 / 83.684 |
| Adaptive80 | 80 / 80.00 / 80 | 76 / 77.29 / 78 | 90.76 / 90.84 / 91.00 | 2.17902 / 1.98175 | 5.93490 / 5.31820 | 16.00871 / 14.43973 | 71.376 / 68.593 |
| NoCorrection80 | 80 / 80.00 / 80 | 76 / 77.27 / 78 | 90.76 / 90.84 / 91.00 | 1.88116 / 1.69663 | 5.11354 / 4.59591 | 19.61843 / 17.04829 | 66.026 / 62.485 |
| Adaptive88 | 84 / 87.98 / 88 | 80 / 85.30 / 87 | 89.69 / 89.89 / 90.52 | 1.57319 / 1.41730 | 4.44623 / 3.99974 | 16.79973 / 14.43878 | 56.676 / 52.743 |
| Adaptive96 | 92 / 95.05 / 96 | 88 / 92.37 / 95 | 88.74 / 89.06 / 89.57 | 0.91195 / 0.82863 | 2.55341 / 2.27273 | 8.11761 / 6.71452 | 32.144 / 28.417 |
| NoCorrection96 | 96 / 96.00 / 96 | 92 / 93.32 / 95 | 88.74 / 88.94 / 89.10 | 0.73117 / 0.69015 | 2.00982 / 1.89207 | 7.96361 / 7.96361 | 21.299 / 19.302 |
| Multi96 | 84 / 95.97 / 96 | 81 / 93.13 / 94 | 88.86 / 88.97 / 90.40 | 1.52557 / 1.36944 | 4.14838 / 3.73895 | 12.20268 / 10.85210 | 58.200 / 54.091 |
| Adaptive112 | 108 / 109.05 / 112 | 104 / 106.57 / 111 | 86.85 / 87.37 / 87.68 | 0.38143 / 0.36058 | 1.07545 / 1.01505 | 4.90679 / 3.54274 | 5.990 / 5.207 |
| Adaptive128 | 124 / 124.09 / 128 | 120 / 121.76 / 127 | 84.95 / 85.57 / 85.78 | 0.14235 / 0.13823 | 0.39752 / 0.38663 | 1.58607 / 1.51360 | 0.432 / 0.406 |
| Adaptive160 | 156 / 156.00 / 156 | 152 / 153.62 / 155 | 81.64 / 81.80 / 81.99 | 0.03481 / 0.03443 | 0.08374 / 0.08322 | 0.27494 / 0.26571 | 0.000 / 0.000 |

Hips position was exact. Mean / peak Hips angle fell from 0.001673 /
0.003003 to 0.000298 / 0.000537 degrees. Replaying both results on the
rig, average hand/foot position error and the share above 10 mm decreased
for every model. Adaptive128 went from 2.806 to 2.647 mm mean and from
3.695% to 3.070% above 10 mm. Two maximum distances increased:
Adaptive96 from 128.97 to 129.28 mm, Adaptive160 from 4.8833 to 4.8864 mm.
Smaller local rotation errors do not guarantee smaller world-space errors.

For quality, prefer Adaptive128 here. For over 90% savings, NoCorrection80
saved 90.84% but its 17.05 degree peak is not comparable to Adaptive128.
The slot threshold is not a hard limit. Use the standard ErrorBounded
profile below if bounding every joint is more important than packet size.

In an earlier 120-frame Windows Player test before the packed CPU kernel, the Adaptive128 Compact
stream took 135.58 / 41.82 microseconds to encode / decode after 20
warmups, with no managed allocations in that timing region. The older
Humanoid component clocked 72.39 / 42.39 microseconds including Transform
access; the timings do not cover identical work. The extra candidate is
evaluated only by the sender. The Player exercised all ten Compact models,
including switching live Humanoid components back to legacy mode.
The Editor probe with the 92 B rotation .andc sampled every 41st packet on
the GPU (max quaternion vector difference 3.817e-7 versus CPU). It also
checked reordered, skipped, truncated and damaged packets. A separate VM
probe checked a 13 B Compact flag and rejected a bit flip, not neural inference.

## Linear motion

`ComparePose.Linear` compares AND2 Adaptive against **retrained** ANDC
Compact Linear. Each pair uses the same nominal byte limit, 51 joints
plus Hips, one correction slot, the same rig and captures as above.
The basis used 6,770 training poses. We used the 820-frame development
set and the separate 5,920-frame motion set to compare design choices.
These are not blind estimates for another performer's motion. Each cell
is AND2 / ANDC Linear. Degrees exclude Hips. Hand and foot distances
are measured on the animated rig. The test checks the packet ceiling;
unlike the same-weight test it does not require per-frame dominance.

| Budget B | Mean B | Mean deg | P95 deg | Peak deg | Above 1 degree % | Mean hand/foot mm |
| --- | --- | --- | --- | --- | --- | --- |
| 64 | 64.00 / 62.07 | 3.8226 / 3.5468 | 9.7286 / 8.9265 | 40.4263 / 38.4512 | 84.325 / 83.684 | 75.957 / 78.110 |
| 80 | 80.00 / 77.37 | 2.1790 / 1.9048 | 5.9349 / 5.0024 | 16.0087 / 15.7130 | 71.376 / 66.458 | 53.814 / 37.958 |
| 88 | 87.98 / 85.21 | 1.5732 / 1.0797 | 4.4462 / 2.7489 | 16.7997 / 7.1617 | 56.676 / 44.471 | 28.325 / 20.374 |
| 96 | 95.05 / 92.05 | 0.9119 / 0.6703 | 2.5534 / 1.6433 | 8.1176 / 4.0975 | 32.144 / 21.640 | 15.977 / 13.445 |
| 112 | 109.05 / 105.59 | 0.3814 / 0.2552 | 1.0754 / 0.6350 | 4.9068 / 2.0752 | 5.990 / 0.760 | 7.106 / 5.076 |
| 128 | 124.09 / 121.44 | 0.1423 / 0.1020 | 0.3975 / 0.2577 | 1.5861 / 0.7574 | 0.432 / 0.000 | 2.806 / 2.146 |
| 160 | 156.00 / 153.29 | 0.0348 / 0.0150 | 0.0837 / 0.0379 | 0.2749 / 0.1346 | 0.000 / 0.000 | 0.440 / 0.318 |

Linear128 used 120 / 121.44 / 123 B (min / mean / max) for 844 B input,
85.61% overall savings. No sample exceeded one degree here. Hand/foot peak
was 10.86 mm vs 28.64 mm on AND2. The 64 B setting reduced angular error
but **increased** mean hand/foot distance. Avoid it for precise contacts.
For a hard per-joint bound use standard ErrorBounded. With the 92 B linear
rotation `.andc` alone, that profile used 117 B with a 0.748 degree maximum
on this set (no Hips). Compact with zero slots, **including** Hips, had a
0.757 degree maximum. The largest sampled GPU quaternion difference for
those two tests was below 3e-7.

### CPU cost

Windows x64 Mono Player on the i9-13900K, processor affinity 0xff.
Times are median / p95 microseconds after 64 warmups, 2,048 evenly spaced
samples per model, same synthetic Hips and real joint inputs for each pair.
Includes writing the frame and copying out the result, not scene graph
access or transport. No measured managed allocations on the test thread.
Before = runtime at `64a262a` with the benchmark from `58beb91`.
The four-wide accumulation order in the packed CPU kernel matches the
original dot product. All 59,200 same-weight regression pairs passed again.

| 128 B model and format | Encode | Decode |
| --- | ---: | ---: |
| AND2 Adaptive, reference in final run | 66.90 / 95.60 | 37.90 / 54.60 |
| ANDC Adaptive, before | 135.10 / 184.20 | 40.80 / 58.20 |
| ANDC Adaptive, current, no retraining | 96.70 / 132.10 | 25.10 / 39.90 |
| ANDC Linear, current | 47.80 / 70.30 | 16.30 / 27.70 |

The packed weights are shared, created lazily, and separate from serialized
weights. For Linear128 here (153 features, 92 latents), encoder and decoder
cache 96 x 154 and 160 x 93 floats, respectively, about 116 KiB together.
The allocation and first-use costs are outside the warm measurements.

### GPU cost

D3D11 hardware timestamp queries on **two physical adapters**, not estimated
from a 4090. This is the pixel shader for `ANDCTryOpen`, `ANDCTryField` and
`ANDCTryRead` once per joint, using a GPU-resident RGBA32 packet texture,
not a Unity frame, full skinning, CRC or data upload.
The fixture draws 51 joints per pose. Each batch size used 8 warmups
and 41 timed batches of repeated draws. Median microseconds per draw:

| GPU, 128 B model | 1 pose | 16 | 64 | 256 |
| --- | ---: | ---: | ---: | ---: |
| Intel UHD 770, Adaptive before | 5.10 | 26.73 | 102.74 | 409.80 |
| Intel UHD 770, Adaptive current | 4.57 | 21.32 | 81.21 | 326.63 |
| Intel UHD 770, Linear current | 3.44 | 16.16 | 61.42 | 245.91 |
| RTX 4090, Adaptive before | 0.83 | 1.34 | 2.43 | 7.78 |
| RTX 4090, Adaptive current | 0.70 | 0.89 | 1.57 | 5.75 |
| RTX 4090, Linear current | 0.67 | 0.74 | 1.34 | 4.74 |

Before timing, the test compared all 256 x 51 quaternion outputs on each
adapter to the CPU. Maximum absolute component difference was below 3e-7
across Adaptive96/128, Multi96 and Linear96/128/160. The Intel test uses
the same shader include and exported Unity packets in a native DX11 host;
the Unity Player ran on NVIDIA. These timings are not a supported avatar count.

## Standard model trade-off

Unity Editor, same 5,920 held-out poses, 51 non-Hips local rotations
(816 B), bound 1.5 degrees. This is **not** the 844 B full pose with Hips.
All 301,920 rotation samples in each row met the bound. The same split was
used for model comparisons; evaluate a fresh capture before deployment.

| Latent B | Packet B min / mean / max | Saved min / total / max | Mean / peak degrees |
| ---: | ---: | ---: | ---: |
| 56 | 81 / 147.12 / 191 | 76.59 / 81.97 / 90.07% | 0.521605 / 1.49998 |
| 68 | 93 / 112.56 / 191 | 76.59 / 86.21 / 88.60% | 0.446173 / 1.49988 |
| 80 | 105 / 108.88 / 183 | 77.57 / 86.66 / 87.13% | 0.269799 / 1.49988 |
| 92 | 117 / 117.14 / 129 | 84.19 / 85.64 / 85.66% | 0.142597 / 1.49912 |

The 80 B latent gave the smallest total here. Prefer 92 B if peak size and
mean error matter. More aggressive latent compression can cost more in
corrections. Packing each corrected rotation with a verified bound instead
of a raw quaternion reduced the 80 B model's mean packet from 113.75 B
and the 92 B model's observed maximum from 153 B. It raised their mean errors
from 0.254098 and 0.142445 degrees respectively. The 92 B model used
corrections on 135 frames. Max sampled CPU vs GPU difference 3.817e-7.
This standard bounded run did not reach 90% average savings.
Do not budget for the measured peak as a hard limit. An unfamiliar motion
may require fallback; use an explicit budget and handle a rejected send.

## Test matrix

- C# tests cover 15 types, absent and empty values, UTF-8 and malformed
  strings, exact float bit patterns, CRC, type and schema rejection, range
  escape, mixed budgets, block modes, offset buffers, and 800 randomized
  input/mutation pairs per target. GPU probes compare 1,942 elements per
  shader-readable target. The Windows Player exercised the 14 original
  models and seven new linear ones, 120 frames each. The 30,000-update
  mixed-data test still measured zero managed allocations on its thread.
- Not tested: sustained network load, IL2CPP, mobile/Quest, other GPUs
  and drivers, or cross-platform neural error guarantees.

## Reproduce

Run from the repository root with Unity closed on the labs. Use the
`Invoke-Lab` PowerShell function and fixture export in [README](README.md).
`Invoke-Lab DataProbe.Run` and `Invoke-Lab RateProbe.Run` require no training.
The remaining commands use PyTorch, NumPy and your own train/holdout motion.

```powershell
$train = "Packages/com.kibalab.andc/Tools~/train_vectors.py"
python Validation~/controls.py
python $train "$lab/Results/lights-train.csv" "$lab/Assets/Generated/Lights.andc" --test "$lab/Results/lights-test.csv" --bytes 12 --tolerance 0.002
foreach ($b in 56,68,80,92) {
    $model = if ($b -eq 92) { "Rotations" } else { "R$b" }
    python $train "$lab/Results/train.andcposes" "$lab/Assets/Generated/$model.andc" --test "$lab/Results/holdout.andcposes" --rotations --bytes $b --tolerance 1.5 --steps 3000
    if ($LASTEXITCODE) { throw "Training failed: $model" }
}
Invoke-Lab VerifyVectors.Compare
Invoke-Lab VerifyVectors.Run
Invoke-Lab VerifyVectors.Budget
Invoke-Lab ComparePose.Run
Invoke-Lab Verify.Run
Invoke-Lab BuildProbe.Run
& "$lab/Results/Player/ANDC.exe" -batchmode -force-d3d11 -logFile "$lab/Results/sustain.log" | Out-Null
```

`ComparePose.Run` writes `Results/pose.csv` and checks for regressions
against AND2 on the same rig (not against the numbers in this table).
It requires the Holdout FBXs and all ten adaptive models.
`Verify.Run` and the standalone fixture require the older motion models
and rig from the validation README.

### Linear and timing runs

After the motion fixtures and original models above, use the `Train` function
from the validation README. The linear comparison writes `Results/linear.csv`.
The cost runner needs a Player built with those weights and the matching
`Results/holdout.andcposes`. Use a quiet machine. Set affinity only where the
mask matches the desired cores.

```powershell
foreach ($b in 64,80,88,96,112,128,160) {
    Train "Linear$b" @('--packet-bytes', $b, '--linear')
}
python "$train" "$lab/Results/train.andcposes" "$lab/Assets/Generated/LinearRotations.andc" --test "$lab/Results/test.andcposes" --rotations --bytes 92 --tolerance 1.5 --linear
Invoke-Lab VerifyVectors.Linear
Invoke-Lab ComparePose.Linear
Invoke-Lab BuildProbe.Run
$r = "$lab/Results"
$p = Start-Process "$r/Player/ANDC.exe" -WindowStyle Hidden -PassThru -ArgumentList "-batchmode -force-d3d11 -andcBenchmark `"$r`" -logFile `"$r/cost.log`""
$p.ProcessorAffinity = [IntPtr]0xff
$p.WaitForExit()
if ($p.ExitCode) { throw 'Player benchmark failed' }
Select-String -Path "$r/cost.log" -Pattern '^ANDC COST'
```

The four CPU pairs in each line are AND2 encode, AND2 decode, Compact
encode, Compact decode (median/p95 in microseconds), all using that line's
model. Compare the Adaptive and Linear rows separately. The Player also
writes `.gpu` fixtures containing schema pixels, packets and CPU reference
rotations. From an x64 MSVC developer shell with the Windows SDK:

```powershell
cl.exe /EHsc /O2 /std:c++17 /FoValidation~/Results/GpuCost.obj /FeValidation~/Results/GpuCost.exe Validation~/GpuCost.cpp d3d11.lib dxgi.lib d3dcompiler.lib
& './Validation~/Results/GpuCost.exe' 'Packages/com.kibalab.andc/Shaders/ANDCData.cginc' 'Validation~/Results/Adaptive128.gpu' 'Validation~/Results/Linear128.gpu'
```

## Recording validation

Use separate, authorized training and evaluation takes. Export headerless CSV rows
in identical channel order, one frame per row, normalized to [0, 1]. For percentage
weights divide by 100 before training and probing. Do not include timestamps.
Do not use evaluation takes to adjust the predictor. The .002 bound corresponds
to 0.2 percentage points. Keep recordings, logs and models outside version control.

From the repository root, using the validation project:

```powershell
$lab = (Resolve-Path 'Validation~').Path
$train = 'Packages/com.kibalab.andc/Tools~/train_vectors.py'
python -B $train "$lab/Results/take-train.csv" "$lab/Assets/Generated/Take.andc" --test "$lab/Results/take-test.csv" --bytes 12 --tolerance .002
& $unity -batchmode -quit -force-d3d11 -projectPath $lab -executeMethod RecordingProbe.Run -andcRecording Results/take-test.csv Assets/Generated/Take.andc -logFile "$lab/Logs/take.log" | Out-Null
```

The probe decodes every packet in native Unity and fails on a missing frame or
out-of-bound component. It compares a standard model-free stream with Compact/2,
including all ANDC overhead. The latter saves 12 B of framing in addition to any
model gains. These are not TSMP network sizes or GPU timings.

**Synthetic smoke test only.** Run `python -B Validation~/controls.py` and repeat
the commands for `lights` and `shapes` instead of `take`. Both have 4,000 training
and 1,200 subsequent test frames from the same smooth generator. These tests do
not contain real show data or the outliers injected in the lighting stress test.

| Channels | Model-free mean / max B | Compact mean / max B | Compact max error |
| --- | --- | --- | --- |
| 128 lights | 153 / 153 | 25 / 25 | .0009941 |
| 64 shape controls | 84.53 / 89 | 25 / 25 | .0013523 |

Neither predictor needed a correction on these particular test sequences.
Keep the packed fallback budget even if a rehearsal produced no corrections.

### Noncommercial performance trace study

These are research measurements, not distributed models. Both source datasets
are [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/).
Do not ship the inputs or fitted weights with the package. Only numeric
controls were used. No sound, images, transcripts or video are needed.

- [MusiLux](https://huggingface.co/datasets/JoeyyyD/MusiLux/tree/2af8598417fa447bfd273d3d1791469241b9b36c),
  Deng et al., [AuraLuxMuse](https://doi.org/10.1145/3829340.3842259), 2026.
  Place the `cue_aligned` JSON files named by `performance_traces.py` in
  the input directory. Split by show, not by cue. Sort timed events, track
  explicit dimmer and RGB percentages divided by 100, and invalidate
  Release/DefaultLink values. Group complete fixture IDs in consecutive
  groups of 32, skipping incomplete and unchanged states. These are cue
  snapshots, **not** a reconstruction of fades, effects or live DMX.
- [SuSuInterActs](https://huggingface.co/datasets/Chuhaojin/SuSuInterActs/tree/9aaaf212d05c5867c2bb08290f40bf523e1aa4b3),
  Jin et al., *SentiAvatar: Towards Expressive and Interactive Digital Humans*,
  2026. Use only the 51-channel ARKit arrays in
  `arkit_data/fbx_to_json_data_susu_retarget_maya`. Keep the first 128 files
  from 20250826 and the first 48 from 20250805 in ZIP member order, in
  directories named for those dates. This is dialogue capture, not dance.

The converter removes any evaluation row identical to a training row at
float32 precision. It removed 21 lighting states and no face frames.
Run from the repository root with local, authorized data in `$inputs`.

```powershell
python -B Validation~/performance_traces.py $inputs lighting
python -B Validation~/performance_traces.py $inputs facial
foreach ($name in 'musilux', 'susu') {
    $model = "Assets/Generated/ResearchOnly-${name}12.andc"
    python -B $train "$lab/Results/$name-train.csv" "$lab/$model" --test "$lab/Results/$name-test.csv" --bytes 12 --tolerance .002
    & $unity -batchmode -quit -force-d3d11 -projectPath $lab -executeMethod RecordingProbe.Run -andcRecording "Results/$name-test.csv" $model -andcRecordingGpu -logFile "$lab/Logs/real-$name.log" | Out-Null
}
```

Unity 2022.3.22f1, D3D11. Mean / peak ANDC bytes at .002 absolute error.

| Input | Train / test rows | Standard, no model | Compact/2 | Compact/2 + Q8 |
| --- | ---: | ---: | ---: | ---: |
| 128 lighting controls | 526 / 375 | 99.27 / 153 | 141 / 141 | 141 / 141 |
| 51 facial controls | 18,062 / 5,459 | 76 / 76 | 64 / 64 | 64 / 64 |

The default 12 B predictor never beat packing on these held-out inputs.
Compact/2 used its packed fallback for every row. The 12 B gain on face
frames came entirely from framing, not inference. Standard compression
was smaller on average for these cues. Every Compact result matched CPU
on GPU, with at most .0019608 deviation from input. The five evaluation
shows are unevenly represented; this is not a production compression guarantee.

### Channel selection on independent traces

The initial study motivated a linear ANDV encoder for repeated
controls. It starts from each channel's most frequent 8-bit value. Each
iteration picks a source channel that most reduces the expected number of
corrections across all outputs, choosing either a constant or a copy of a
selected channel for each output. It minimizes estimated latent plus Q8
correction bytes across groups of four, sampling at most 4,096 training
rows. It does not minimize MSE. The 255/256 gain centers the input on a
power-of-two quantizer step; the runtime still checks the error bound.
This is now the optional `--method channels` path in the package vector trainer.
The default trainer remains neural. The independent evaluation rows are not used for selection.

Use the same training rows. For confirmation add four **new** shows
(`yancheng`, `wenzhou`, `show3`, `shenglong`) and the first 64 ARKit takes
from 20250814 in ZIP order. Exclude exact matches to both earlier splits:
37 lighting states and zero facial frames. These are the same two
noncommercial studies cited above. Do not distribute their fitted weights.

```powershell
python -B Validation~/performance_traces.py $inputs lighting --confirm
python -B Validation~/performance_traces.py $inputs facial --confirm
foreach ($name in 'musilux', 'susu') {
    foreach ($budget in 12, 36) {
        $model = "Assets/Generated/ResearchOnly-${name}ch$budget.andc"
        python -B Packages/com.kibalab.andc/Tools~/train_vectors.py "$lab/Results/$name-train.csv" "$lab/$model" --method channels --test "$lab/Results/$name-confirm.csv" --bytes $budget --tolerance 0.002
        & $unity -batchmode -quit -force-d3d11 -projectPath $lab -executeMethod RecordingProbe.Run -andcRecording "Results/$name-confirm.csv" $model -andcRecordingGpu -logFile "$lab/Logs/confirm-$name-$budget.log" | Out-Null
    }
}
```

Also run the same confirmation split with the original 12 B model.
All figures include ANDC overhead only. Compact/2 with Q8 corrections;
the last two columns use maximum latent budgets, **not** packet limits.

| Input | Standard, no model (mean B) | Original 12 B predictor (mean B) | Selected, 12 B (mean / p99 / peak B) | Selected, 36 B (mean / p99 / peak B) |
| --- | ---: | ---: | ---: | ---: |
| Lighting, 520 states | 80.20 | 141 | 53.94 / 137 / 141 | 49.72 / 105 / 127 |
| Face, 7,802 frames | 76 | 64 | 62.03 / 64 / 64 | 58.40 / 64 / 64 |

At 12 B both models selected eight inputs. At 36 B lighting used 16 inputs
(20 latent bytes) and face used 32 (36 bytes). Prediction was used on
520/520 and 7,006/7,802 rows respectively at the larger budget; the rest
fell back to packing. With float corrections instead, the corresponding
means were 75.40 and 63.33 B. All Compact results were read back on D3D11:
worst input error .0019999, worst CPU/GPU component difference 7.451e-8.
These inputs reward repeated values. Budget 141 and 64 B respectively
for fallback on arbitrary normalized inputs, not the observed means.
Fitting on these sources does not grant commercial permission.
The package trainer reproduced all four Q8 rows above in the Windows Editor on D3D11.
Packing fallbacks (12 B / 36 B) were 1 / 0 for lighting and 4,996 / 796 for face.
The CLI estimates matched the measured means to two decimal places and all four
P99 and maximum sizes. These measurements are not a guarantee for other inputs.
