# TNMC3 validation

Unity 2022.3.22f1, Windows x64 Mono, Direct3D 11, Core i9-13900K and
GeForce RTX 4090. These are single-machine observations, not guaranteed
performance. B means bytes. Savings = 1 - total TNM3 bytes / total source
value bytes. Includes TNM3 framing, not TSMP framing, transport, shader cost
or the pre-shared schema/model. Inputs below are synthetic except the
held-out motion. The private rig, motion, generated models, third-party SDKs
and build artifacts are not in Git.

## Measurements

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
is identical for both encoders. Each pair uses one imported TNM2 model,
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
columns give TNM2 / TNM3 Compact in degrees; the final column counts
joint samples above 1 degree out of 301,920 per model as percentages.

| Model | TNM2 B | Compact B | Compact saved % | Mean | P95 | Worst | Above 1 degree % |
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

In a separate 120-frame Windows Player test, the Adaptive128 Compact
stream took 135.58 / 41.82 microseconds to encode / decode after 20
warmups, with no managed allocations in that timing region. The older
Humanoid component clocked 72.39 / 42.39 microseconds including Transform
access; the timings do not cover identical work. The extra candidate is
evaluated only by the sender. The Player exercised all ten Compact models,
including switching live Humanoid components back to legacy mode.
The Editor probe with the 92 B rotation .tnv sampled every 41st packet on
the GPU (max quaternion vector difference 3.817e-7 versus CPU). It also
checked reordered, skipped, truncated and damaged packets. A separate VM
probe checked a 13 B Compact flag and rejected a bit flip, not neural inference.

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
  shader-readable target. TNMC1/2 regression: 14 models.
- TSMP Core and Luma4 v1.1.0, no SDK: Editor and standalone Player each
  delivered 180 sequential test packets through TSMPController, the encoded
  texture and readback. The CPU frame index and Unicode cue and 32 GPU
  samples per packet were checked. The final packet was 80 B inside 105 B
  of TSMP payload. The test explicitly binds separate endpoints and waits
  for readback before sending again. It does not measure simultaneous video
  frames or exercise OBS, Spout or packet routing.
- TSMP's own value writer fed all 15 types into one 243 B lossless packet.
  Portable differential checks: 1,472 bidirectional cases at precision caps
  2 through 24 plus 1,472 mutations with recomputed CRC. Both decoders
  rejected the same 108 structurally invalid mutations. A valid modified
  value with a recomputed CRC can pass; this is not authentication.
- VRChat Worlds SDK 3.10.4-beta.2 with its bundled UdonSharp: client-mode
  full compile of 22 scripts, proxy serialization and client bytecode run in
  the editor VM, including the inherited inspector lookup and the negative
  cue example. Mixed 149 B packet, 128 calls per direction: about 0.74 ms publish
  and 0.55 ms receive, including VM event dispatch but excluding filling the
  source arrays, TSMP and video transport. A separate 215 B fixture tested
  all 15 types in both directions, bit-exact. These are not VRChat client
  timings. No live upload or in-game test.
- Not tested: sustained network load, IL2CPP, mobile/Quest, other GPUs
  and drivers, or cross-platform neural error guarantees.

## Reproduce

Run from the repository root with Unity closed on the labs. Use the
`Invoke-Lab` PowerShell function and fixture export in [README](README.md).
`Invoke-Lab DataProbe.Run` and `Invoke-Lab RateProbe.Run` require no training.
The remaining commands use PyTorch, NumPy and your own train/holdout motion.

```powershell
$train = "Packages/com.kibalab.tnmc/Tools~/train_vectors.py"
python Validation~/controls.py
python $train "$lab/Results/lights-train.csv" "$lab/Assets/Generated/Lights.tnv" --test "$lab/Results/lights-test.csv" --bytes 12 --tolerance 0.002
foreach ($b in 56,68,80,92) {
    $model = if ($b -eq 92) { "Rotations" } else { "R$b" }
    python $train "$lab/Results/train.tnposes" "$lab/Assets/Generated/$model.tnv" --test "$lab/Results/holdout.tnposes" --rotations --bytes $b --tolerance 1.5 --steps 3000
    if ($LASTEXITCODE) { throw "Training failed: $model" }
}
Invoke-Lab VerifyVectors.Compare
Invoke-Lab VerifyVectors.Run
Invoke-Lab VerifyVectors.Budget
Invoke-Lab ComparePose.Run
Invoke-Lab Verify.Run
Invoke-Lab BuildProbe.Run
& "$lab/Results/Player/TNMC.exe" -batchmode -force-d3d11 -logFile "$lab/Results/sustain.log" | Out-Null
```

`ComparePose.Run` writes `Results/pose.csv` and checks for regressions
against TNM2 on the same rig (not against the numbers in this table).
It requires the Holdout FBXs and all ten adaptive models.
`Verify.Run` and the standalone fixture require the older motion models
and rig from the validation README. The integration lab does not. Supply
local repositories containing the `v1.1.0` tags and optionally a Unity
project containing embedded Worlds SDK packages. Omit both Worlds options
for an SDK-free test.

```powershell
& './Integration~/Prepare.ps1' -Core 'path/to/TSMP-Core' -Luma4 'path/to/TSMPCodec-Luma4' -WorldsProject 'path/to/world-project'
& './Integration~/Run.ps1' -Worlds
```

The integration lab exports the tagged dependencies and references the
actual local TNMC packages. UdonSharp may rewrite the generated program
asset on compile. Do not commit project-specific serialized program
references. Test logs and executables are under
`Integration~/Lab/{Native,Worlds}/Results` and `Validation~/Results`.
