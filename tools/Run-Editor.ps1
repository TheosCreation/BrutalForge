[CmdletBinding()]
param([string]$Project='Games/YoureHereAgain/game.project.xml',[string]$Scene,[switch]$SmokeTest)
$ErrorActionPreference='Stop'
$editorRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$editorDotnet=Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if(-not (Test-Path -LiteralPath $editorDotnet)) {$editorDotnet=(Get-Command dotnet -ErrorAction Stop).Source}
$editorProject=[IO.Path]::GetFullPath($Project)
[xml]$editorManifest=Get-Content -LiteralPath $editorProject -Raw
if($editorManifest.'game-project'.editor.previewProject) {
    $previewProject=Join-Path (Split-Path $editorProject) $editorManifest.'game-project'.editor.previewProject
    if(Test-Path -LiteralPath $previewProject) {& $editorDotnet build $previewProject -v quiet;if($LASTEXITCODE -ne 0) {throw 'Game preview extension build failed.'}}
}
$editorArguments=@('run','--project',(Join-Path $editorRoot 'Engine/BrutalForge.Editor/BrutalForge.Editor.csproj'),'--','--project',$editorProject)
if($Scene) {$editorArguments+=@('--scene',[IO.Path]::GetFullPath($Scene))}
if($SmokeTest) {$editorArguments+='--smoke-test'}
& $editorDotnet @editorArguments
if($LASTEXITCODE -ne 0) {throw "Editor exited with code $LASTEXITCODE"}
