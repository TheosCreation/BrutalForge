[CmdletBinding()]
param([switch]$SkipGpu)
$ErrorActionPreference='Stop'
$testRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$testDotnet=Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if(-not (Test-Path -LiteralPath $testDotnet)) {$testDotnet=(Get-Command dotnet -ErrorAction Stop).Source}
& $testDotnet build (Join-Path $testRoot 'BrutalForge.Engine.slnx') -c Release -v quiet
if($LASTEXITCODE -ne 0) {throw 'Workspace build failed.'}
$testRunner=Join-Path $testRoot '.build/bin/BrutalForge.Tests/Release/net10.0/BrutalForge.Tests.dll'
foreach($testFlag in @('--startup-test','--editor-tools-test','--flexible-scene-test','--content-inspector-test','--architecture-test','--port-test','--port-pose-test','--port-animation-test','--port-gameplay-test','--port-spawner-test','--port-parity-test','--port-editor-test','--octnav-test','--port-ui-test','--source-correction-test','--source-runtime-test','--model-import-test','--audio-test','--self-test')) {
    & $testDotnet $testRunner $testFlag
    if($LASTEXITCODE -ne 0) {throw "Regression failed: $testFlag"}
}
if(-not $SkipGpu) {
    & $testDotnet $testRunner --content-browser-test
    if($LASTEXITCODE -ne 0) {throw 'Content browser/prefab window regression failed.'}
    & $testDotnet $testRunner --ui-prefab-test
    if($LASTEXITCODE -ne 0) {throw 'UI prefab regression failed.'}
    & $testDotnet $testRunner --editor-inspector-test
    if($LASTEXITCODE -ne 0) {throw 'Editor inspector layout regression failed.'}
    & $testDotnet $testRunner --startup-gpu-test
    if($LASTEXITCODE -ne 0) {throw 'Startup splash rendering regression failed.'}
    & $testDotnet $testRunner --menu-preview-test
    if($LASTEXITCODE -ne 0) {throw 'Editor/player menu presentation regression failed.'}
    & $testDotnet $testRunner --editor-gizmo-test
    if($LASTEXITCODE -ne 0) {throw 'Editor transform gizmo regression failed.'}
    foreach($testFlag in @('--port-render-parity-test','--port-particle-render-test','--port-ui-render-test')) {
        & $testDotnet $testRunner --campaign $testFlag --no-audio
        if($LASTEXITCODE -ne 0) {throw "GPU regression failed: $testFlag"}
    }
    & $testDotnet build (Join-Path $testRoot 'Games/YoureHereAgain/Editor/YoureHereAgain.Editor.csproj') -v quiet
    if($LASTEXITCODE -ne 0) {throw 'Game preview extension build failed.'}
    & $testDotnet run --project (Join-Path $testRoot 'Engine/BrutalForge.Editor/BrutalForge.Editor.csproj') -c Release --no-build -- --project (Join-Path $testRoot 'Games/YoureHereAgain/game.project.xml') --play-smoke-test
    if($LASTEXITCODE -ne 0) {throw 'Embedded editor/player smoke test failed.'}
    & $testDotnet run --project (Join-Path $testRoot 'Engine/BrutalForge.Editor/BrutalForge.Editor.csproj') -c Release --no-build -- --project (Join-Path $testRoot 'Games/YoureHereAgain/game.project.xml') --detached-play-smoke-test
    if($LASTEXITCODE -ne 0) {throw 'Detached editor Game panel smoke test failed.'}
}
Write-Host 'Workspace checks passed.'


