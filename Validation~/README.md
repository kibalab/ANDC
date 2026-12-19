# ANDC validation

This Unity 2022.3.22f1 project loads the package from the adjacent source tree.
Motion assets, trained weights and build outputs are local only.

## Live motion terminal

On Windows, build the validation Player with `BuildProbe.Run` after importing
the rig, the development animation and `Assets/Generated/Linear128.andc`.
From the repository root run:

```powershell
python Validation~/stream.py --fps 60
```

To compare the low-error preset, build the Player with `Calibrated128.andc`
as described in the [calibration study](Hybrid.md#linear-calibration).
Run `python Validation~/stream.py --calibrated --fps 60 --seconds 30`.
This selects Calibrated128, Standard and a 0.20 degree limit. Confirm
the selected settings in `Results/stream.log` after rebuilding the Player.
Without this flag, the original Linear128 / Adaptive / 0.25 run is unchanged.

Use Python 3.10+ and an ANSI terminal of at least 64 columns by 14 rows.
Space freezes only the display, R resets the counters and Q quits, leaving
the overall results in the terminal. Use `--seconds 30` to end a run
automatically. Supported target rates are 30, 60, 90 and 120 Hz.
Redirected output contains only the final summary unless you use `--live`.
Set `NO_COLOR=1` to disable color.

The Player loops the development clip through independent BoundedPose
encoder and decoder instances, including Hips and the 51 model joints.
The decoded pose is applied to a second rig. The terminal verifies the
packet CRC32 independently. No TSMP transport or video encoder is involved.

Live timings, average frame sizes, bitrates and joint errors use the last
second and refresh five times per second. The decoded count and frames
over the selected angular bound are cumulative. Times exclude animation, pose
application and terminal display. Packet sizes include CRC32 but exclude
localhost telemetry. Both sides of the bitrate comparison use the same
emitted frames, including packets that failed to decode. Rejected inputs
never count as compression savings. The denominator for decoded frames also
includes gaps in the Player's telemetry sequence. The display separates
encoder rejections, invalid packets and missing indices. These are not a
measurement of network loss or missed Unity frame deadlines. A gap, a
failed frame, an out-of-order index or a bound violation fails the run.
Inspect `Results/stream.log` for Player errors. Run
`python -B Validation~/test_stream.py` to check the counters without Unity.

## Reproduce

1. In this project, add a Humanoid rig at `Assets/Fixtures/Rig.fbx` and at
   least two Humanoid motion FBXs under `Assets/Fixtures`. Ensure every
   bone is accessible. For the full sweep use at least 43 non-Hips joints.
   Use clips with visible wrist motion. The last clip in ordinal file order
   is used for development evaluation. For a second evaluation set, put
   additional clips under `Assets/Fixtures/Holdout`. These are never included
   in the training export. All clips are sampled at 30 Hz.
2. Run the following in PowerShell from the repository root. Use a Python
   environment with NumPy and PyTorch. Do not open the project elsewhere.
   Check each exit code before continuing. A graphics device is required.

```powershell
$unity = 'C:/Program Files/Unity/Hub/Editor/2022.3.22f1/Editor/Unity.exe'
$lab = (Resolve-Path 'Validation~').Path
New-Item -Type Directory -Force "$lab/Results"
function Invoke-Lab($method) {
    & $unity -batchmode -quit -force-d3d11 -projectPath $lab -executeMethod $method -logFile "$lab/Results/$method.log" | Out-Null
    if ($LASTEXITCODE) { throw $method }
}
Invoke-Lab Fixture.Export
if (Test-Path "$lab/Assets/Fixtures/Holdout") { Invoke-Lab Fixture.ExportHoldout }
function Train($name, $options) {
    python Packages/com.kibalab.andc/Tools~/train.py "$lab/Results/train.andcposes" "$lab/Assets/Generated/$name.andc" --test "$lab/Results/test.andcposes" @options
    if ($LASTEXITCODE) { throw "training failed: $name" }
}
foreach ($k in 32,64,96,128) {
    Train "Dance$k" @('--latent', $k)
}
foreach ($b in 64,80,88,96,112,128,160) {
    Train "Adaptive$b" @('--packet-bytes', $b)
}
foreach ($b in 80,96) {
    Train "NoCorrection$b" @('--packet-bytes', $b, '--corrections', 0)
}
Train Multi96 @('--packet-bytes', 96, '--corrections', 4)
Invoke-Lab Verify.Run
Invoke-Lab BuildProbe.Run
& "$lab/Results/Player/ANDC.exe" -batchmode -force-d3d11 -logFile "$lab/Results/player.log" | Out-Null
if ($LASTEXITCODE) { throw 'player failed' }
```

Verify.Run checks CPU packet round trips, sign equivalence, rejection of invalid
packets, model mismatches, two Animator rigs, disabled receivers and CPU/GPU
agreement. It compares compact vs padded packets, checks that corrections do
not increase local errors and rejects invalid, duplicate and truncated records.
It reads all models in Assets/Generated and uses Results/holdout.andcposes if
present. Use a fresh output directory when changing rigs or clip sets.
BuildProbe.Run builds a Windows x64 Mono executable with all generated models.
The player samples 120 poses per model, applies each to the second rig, checks
wrist motion, and compares shader readback to applied rotations 12 times.
It exits automatically.

## Local measurements

Unity 2022.3.22f1, Windows, Direct3D 11, RTX 4090, i9-13900K. One rig with
51 local joints plus Hips. Seven dance clips provided 6,770 training poses.
All variants used 3,000 Adam steps. On the separate 820-pose clip used during
development, AND1 at 96 B averaged 2.538 degrees, and AND2 with one slot at
96 B averaged 0.515 degrees and 93.07 B.

The table uses **seven additional clips, 5,920 poses**. Angles are local
quaternion errors in degrees across all non-Hips joints. Reach measures the
distance between original and decoded hand and foot positions on the same
rig in millimeters, holding Hips fixed (one Unity unit = one meter). Sizes
include the 32-byte header and exclude transport overhead. Slots are reserved
at training time. The sender used the 1.5 degree threshold.

| Model | Limit (B) | Slots | Mean B | Mean deg | P95 deg | Max deg | Mean reach mm | Max reach mm |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| AND1 | 96 | 0 | 96.00 | 4.731 | 14.274 | 42.165 | 74.35 | 448.53 |
| AND1 | 160 | 0 | 160.00 | 3.507 | 11.802 | 34.587 | 49.28 | 306.80 |
| AND2 | 64 | 1 | 64.00 | 3.823 | 9.729 | 40.426 | 75.95 | 551.45 |
| AND2 | 80 | 0 | 80.00 | 1.881 | 5.114 | 19.618 | 36.25 | 486.02 |
| AND2 | 80 | 1 | 80.00 | 2.179 | 5.935 | 16.009 | 53.82 | 394.43 |
| AND2 | 88 | 1 | 87.98 | 1.573 | 4.446 | 16.800 | 28.32 | 315.48 |
| AND2 | 96 | 0 | 96.00 | 0.731 | 2.010 | 7.964 | 14.34 | 158.76 |
| AND2 | 96 | 1 | 95.05 | 0.912 | 2.553 | 8.118 | 15.98 | 128.97 |
| AND2 | 96 | 4 | 95.97 | 1.526 | 4.148 | 12.203 | 25.67 | 210.76 |
| AND2 | 112 | 1 | 109.05 | 0.381 | 1.075 | 4.907 | 7.11 | 62.96 |
| AND2 | 128 | 1 | 124.09 | 0.142 | 0.398 | 1.586 | 2.81 | 28.64 |
| AND2 | 160 | 1 | 156.00 | 0.035 | 0.084 | 0.275 | 0.44 | 4.89 |

At 96 B, one slot improved the same model's worst angle from 10.473 to
8.118 degrees, with 4,511 corrections across 5,920 packets. But training
without any slots spent four more bytes on base data and produced a lower
mean and maximum angle. Its worst hand/foot deviation was higher. Training
with four slots cost too many base bits on these clips.

For 165 sampled poses per model across both sets, the largest sign-invariant
Euclidean distance between CPU and GPU output quaternions was below 5e-7.
This checks implementation agreement, not fidelity to the input.

### Compression and threshold exceedance

For the same 5,920 poses, the raw reference is 52 float32 quaternions and
one float32 position (844 bytes). Savings = 100 * (1 - compact bytes / raw
bytes), including the ANDC header but excluding transport and shared weights.
The largest savings correspond to the smallest packet. The table reports
observed sizes, not the possible range of the model. Sending a full padded
array instead uses the limit on every frame.

The one-slot profiles below use 51 non-Hips joint angles and four hand/foot
positions per frame. A hit is a joint above 3 degrees. Joint % counts hits
over all 301,920 joint samples. Frame % counts frames with at least one hit;
reach frame % counts frames with any hand or foot more than 30 mm off.

| Limit B | Bytes min / mean / max | Savings % max / mean / min | Most hits in one frame | Joint % | Frame % | Reach frame % |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 64 | 64 / 64.00 / 64 | 92.417 / 92.417 / 92.417 | 45 | 51.7097 | 100.00 | 99.86 |
| 80 | 80 / 80.00 / 80 | 90.521 / 90.521 / 90.521 | 41 | 23.5013 | 92.64 | 95.14 |
| 88 | 84 / 87.98 / 88 | 90.047 / 89.576 / 89.573 | 33 | 11.4471 | 51.35 | 61.25 |
| 96 | 92 / 95.05 / 96 | 89.100 / 88.738 / 88.626 | 22 | 3.0525 | 29.24 | 30.68 |
| 112 | 108 / 109.05 / 112 | 87.204 / 87.079 / 86.730 | 3 | 0.0464 | 2.20 | 4.21 |
| 128 | 124 / 124.09 / 128 | 85.308 / 85.297 / 84.834 | 0 | 0.0000 | 0.00 | 0.00 |
| 160 | 156 / 156.00 / 156 | 81.517 / 81.517 / 81.517 | 0 | 0.0000 | 0.00 | 0.00 |

The `ANDC size` and `ANDC exceed` log lines include totals, minimum and
maximum simultaneous hits and rates at 1, 3, 5 degrees and 10, 30, 50 mm.
These are strict thresholds for reconstruction error, not packet loss or
perceptual guarantees. For example, at 128 B no joint exceeded 3 degrees,
but 581 frames had a joint above 1 degree.

### Windows player CPU probe

Mean microseconds per sample on the development clip, 20 warm-up and 100
timed iterations per model. Includes Transform reads and writes, excludes
clip evaluation, GPU work and transport. Measured managed allocations on the
calling thread were zero in the timed regions. This is a local microbenchmark,
not an end-to-end frame time or a cross-platform performance guarantee.

| Model | Limit | Slots | Capture + encode | Decode + apply |
| --- | ---: | ---: | ---: | ---: |
| AND1 | 96 B | 0 | 21.05 | 31.11 |
| AND2 | 80 B | 1 | 68.04 | 39.93 |
| AND2 | 96 B | 0 | 29.21 | 41.84 |
| AND2 | 96 B | 1 | 69.41 | 41.45 |
| AND2 | 128 B | 1 | 69.36 | 41.59 |
