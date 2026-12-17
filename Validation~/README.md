# TNMC validation

This Unity 2022.3.22f1 project loads the package from the adjacent source tree.
Motion assets, trained weights and build outputs are local only.

## Reproduce

1. In this project, add a Humanoid rig at `Assets/Fixtures/Rig.fbx` and at
   least two Humanoid motion FBXs under `Assets/Fixtures`. Ensure every
   bone is accessible. For the full sweep use at least 43 non-Hips joints.
   Use clips with visible wrist motion. The last clip in ordinal file order
   is held out. All clips are sampled at 30 Hz.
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
foreach ($k in 32,64,96,128) {
    python Packages/com.kibalab.tnmc/Tools~/train.py "$lab/Results/train.tnposes" "$lab/Assets/Generated/Dance$k.tnmc" --test "$lab/Results/test.tnposes" --latent $k
    if ($LASTEXITCODE) { throw "training failed: $k" }
}
Invoke-Lab Verify.Run
Invoke-Lab BuildProbe.Run
& "$lab/Results/Player/TNMC.exe" -batchmode -force-d3d11 -logFile "$lab/Results/player.log" | Out-Null
if ($LASTEXITCODE) { throw 'player failed' }
```

Verify.Run checks CPU packet round trips, sign equivalence, rejection of invalid
packets, model mismatches, two Animator rigs, disabled receivers and CPU/GPU
agreement. BuildProbe.Run builds a Windows x64 Mono executable with Dance64.
The player samples 120 poses, applies each to the second rig, checks wrist
motion, and compares shader readback to applied joint rotations 12 times.
It exits automatically. These are functional tests, not real-time benchmarks.

## Local measurements

Unity 2022.3.22f1, Windows, D3D11, RTX 4090. Seven dance clips (6,770 training
poses), one separate clip (820 evaluation poses), 51 local joints plus Hips.
All variants used 3,000 Adam steps. Errors are degrees across all non-Hips
joint samples as measured in Unity. The same evaluation clip was used to
compare designs; it is not an independent benchmark of generalization.

| K | Full packet | Mean | P95 | Worst |
| ---: | ---: | ---: | ---: | ---: |
| 32 | 64 B | 5.783 | 15.333 | 41.929 |
| 64 | 96 B | 2.534 | 6.443 | 19.190 |
| 96 | 128 B | 1.766 | 5.321 | 18.715 |
| 128 | 160 B | 1.662 | 4.883 | 18.181 |

For 20 sampled frames per model the largest sign-invariant Euclidean
distance between CPU and GPU output quaternions was below 5e-7.
This checks implementation agreement, not fidelity to the input.
Different rigs, motions, training seeds and hardware can give different results.
