param(
    [Parameter(Mandatory)] [string] $Core,
    [Parameter(Mandatory)] [string] $Luma4,
    [string] $WorldsProject
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/..").Path
$lab = Join-Path $PSScriptRoot 'Lab'
New-Item -ItemType Directory -Force $lab | Out-Null

function Export-Package($repo, $name) {
    $archive = "$lab/$name.zip"
    git -C $repo archive --format=zip --output=$archive v1.1.0 "Packages/$name"
    if ($LASTEXITCODE) { throw "Cannot export $repo v1.1.0" }
    Expand-Archive -Force -LiteralPath $archive -DestinationPath $lab
}
Export-Package $Core 'com.kibalab.tsmp.core'
Export-Package $Luma4 'com.kibalab.tsmp.codec.luma4'

function Add-Lab($name, $withSdk) {
    $project = "$lab/$name"
    foreach ($part in 'Assets','Packages','ProjectSettings','Results') {
        New-Item -ItemType Directory -Force "$project/$part" | Out-Null
    }
    Copy-Item "$root/Validation~/ProjectSettings/ProjectVersion.txt" "$project/ProjectSettings/"
    Copy-Item "$PSScriptRoot/$name/*" -Destination "$project/Assets" -Recurse -Force
    Copy-Item "$root/Packages/com.kibalab.tsmp.andc/Samples~/Cue/ANDCCue.cs" "$project/Assets/"
    if (!$withSdk) {
        Copy-Item "$root/Packages/com.kibalab.andc/Samples~/Data/ANDCDataLoopback.cs" "$project/Assets/"
    }
    $packages = [ordered]@{
        'com.kibalab.tsmp.core' = 'file:../../Packages/com.kibalab.tsmp.core'
        'com.kibalab.tsmp.codec.luma4' = 'file:../../Packages/com.kibalab.tsmp.codec.luma4'
        'com.kibalab.andc' = 'file:../../../../Packages/com.kibalab.andc'
        'com.kibalab.tsmp.andc' = 'file:../../../../Packages/com.kibalab.tsmp.andc'
        'com.unity.textmeshpro' = '3.0.6'
        'com.unity.timeline' = '1.7.6'
        'com.unity.ugui' = '1.0.0'
    }
    if ($withSdk) {
        $sdk = (Resolve-Path "$WorldsProject/Packages").Path
        foreach ($package in 'com.vrchat.base','com.vrchat.worlds') {
            if (!(Test-Path "$sdk/$package/package.json")) { throw "Missing $package" }
            if (!(Test-Path "$project/Packages/$package")) {
                Copy-Item "$sdk/$package" -Destination "$project/Packages" -Recurse
            }
        }
        $manifest = Get-Content "$sdk/manifest.json" -Raw | ConvertFrom-Json
        foreach ($pair in $manifest.dependencies.psobject.Properties) {
            if ($pair.Name.StartsWith('com.unity.') -and $pair.Value -match '^[0-9]') {
                $packages[$pair.Name] = $pair.Value
            }
        }
    }
    @{dependencies=$packages} | ConvertTo-Json | Set-Content -Encoding UTF8 "$project/Packages/manifest.json"
}
Add-Lab Native $false
if ($WorldsProject) { Add-Lab Worlds $true }
