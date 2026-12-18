param(
    [string] $Unity = 'C:/Program Files/Unity/Hub/Editor/2022.3.22f1/Editor/Unity.exe',
    [switch] $Worlds
)

$ErrorActionPreference = 'Stop'
function Test-Lab($name, $test, $expected, $quit = $false) {
    $root = "$PSScriptRoot/Lab/$name"
    $log = "$root/Results/$test.log"
    if (!(Test-Path "$root/Packages/manifest.json")) { throw "Run Prepare.ps1 for $name first" }
    $exe = $Unity
    $options = "-batchmode -force-d3d11 -logFile `"$log`""
    if ($test -eq 'Player') {
        $exe = "$root/Results/Player/Bridge.exe"
    } else {
        $options += " -projectPath `"$root`" -executeMethod $test"
        if ($quit) { $options += ' -quit' }
    }
    $process = Start-Process -FilePath $exe -WindowStyle Hidden -ArgumentList $options -PassThru
    $process.WaitForExit()
    $messages = Get-Content -LiteralPath $log
    $messages | Select-String '^TNMC (BRIDGE|VM|BUILD)'
    if ($name -eq 'Worlds' -and !($messages -match '^TNMC VM sample PASS')) { throw "Cue verification failed: $log" }
    if ($process.ExitCode -ne 0 -or !($messages -match $expected) -or
        ($messages -match 'does not exist any longer|^Field for .*does not exist|^Shader error|^Exception:')) {
        throw "Failed $test. See $log"
    }
}
Test-Lab Native 'BridgeProbe.Run' '^TNMC BRIDGE PASS frames=180 '
Test-Lab Native 'BridgeProbe.Build' '^TNMC BUILD PASS ' $true
Test-Lab Native Player '^TNMC BRIDGE PASS frames=180 '
if ($Worlds) { Test-Lab Worlds 'VmProbe.Run' '^TNMC VM PASS ' }
