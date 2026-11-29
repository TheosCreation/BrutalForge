[CmdletBinding()]
param([string]$Project='Games/YoureHereAgain/game.project.xml',[switch]$SmokeTest)
$ErrorActionPreference='Stop'
$editorDotnet=Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if(-not (Test-Path -LiteralPath $editorDotnet)) {$editorDotnet=(Get-Command dotnet -ErrorAction Stop).Source}
$editorOutput=Join-Path (Join-Path $PSScriptRoot 'artifacts') ('BrutalForge.Editor-win-x64-'+(Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
& $editorDotnet publish (Join-Path $PSScriptRoot 'Engine/BrutalForge.Editor/BrutalForge.Editor.csproj') -c Release -r win-x64 --self-contained true -o $editorOutput
if($LASTEXITCODE -ne 0) {throw 'Editor publish failed.'}
$editorProject=[IO.Path]::GetFullPath($Project)
[xml]$editorManifest=Get-Content -LiteralPath $editorProject -Raw
if($editorManifest.'game-project'.editor.previewProject) {
    $editorPreviewOutput=Join-Path $editorOutput 'GamePreview'
    & $editorDotnet build ([IO.Path]::GetFullPath((Join-Path (Split-Path $editorProject) $editorManifest.'game-project'.editor.previewProject))) -c Release -o $editorPreviewOutput -v quiet
    if($LASTEXITCODE -ne 0) {throw 'Game preview extension build failed.'}
    [IO.File]::WriteAllText((Join-Path $editorPreviewOutput 'project-path.txt'),$editorProject)
}
if($SmokeTest) {
    & (Join-Path $editorOutput 'BrutalForge.Editor.exe') --project $editorProject --smoke-test
    if($LASTEXITCODE -ne 0) {throw 'Published editor smoke test failed.'}
}
Write-Host "Editor: $(Join-Path $editorOutput 'BrutalForge.Editor.exe')"
