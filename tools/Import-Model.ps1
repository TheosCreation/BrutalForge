[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Path,[float]$Scale=1,[switch]$StaticCollider)
$ErrorActionPreference='Stop'
$modelProjectRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$modelDotnet=Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if(-not (Test-Path -LiteralPath $modelDotnet)) {$modelDotnet=(Get-Command dotnet -ErrorAction Stop).Source}
$modelPath=if([IO.Path]::IsPathRooted($Path)) {$Path} else {[IO.Path]::GetFullPath($Path)}
$modelArguments=@('run','--project',(Join-Path $modelProjectRoot 'Tools/BrutalForge.Import/BrutalForge.Import.csproj'),'--','--import-model',$modelPath,'--model-scale',$Scale.ToString([Globalization.CultureInfo]::InvariantCulture))
if($StaticCollider) {$modelArguments+='--model-collider'}
& $modelDotnet @modelArguments
if($LASTEXITCODE -ne 0) {throw "Model import failed with exit code $LASTEXITCODE"}
