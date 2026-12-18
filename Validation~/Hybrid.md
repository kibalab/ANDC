# TNMC3 bounded compression study

## Phase 0: controls

Baseline: b0552ee, Unity 2022.3.22f1 Windows Mono x64, i9-13900K
(affinity 0xff), DX11. Use the [lab setup](README.md) and the models
in [the motion comparison](TNMC3.md). The extra Challenge and Blind
folders under Assets/Fixtures contain separate Humanoid FBXs not in
training. Run Fixture.ExportChallenge first. Reserve Fixture.ExportBlind
until decisions are frozen. Raw assets and generated files stay local.

BuildProbe.Run builds the Player. Invoke it with
`-batchmode -force-d3d11 -tnmcStudy <absolute Results directory> phase0`.
The final argument names two CSV files (summary and per-joint peaks).
Use `blind` for a final-only run. The Player samples the exported 51
rotations and identical synthetic Hips for each method (844 B raw).
Raw, FP16, uniform and smallest-three use standard TNMC3 framing with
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
| TNMC2 Adaptive128 | 124.09 | 1.5861 | 39,253 | 66.9 / 38.0 |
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
