[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Name,[string]$Destination)
$ErrorActionPreference='Stop'
$templateRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$templateDotnet=Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if(-not (Test-Path -LiteralPath $templateDotnet)) {$templateDotnet=(Get-Command dotnet -ErrorAction Stop).Source}
if(-not $Destination) {$Destination=Join-Path (Join-Path $templateRoot 'Games') $Name}
& $templateDotnet run --project (Join-Path $templateRoot 'Engine/BrutalForge.Cli/BrutalForge.Cli.csproj') -- new $Name ([IO.Path]::GetFullPath($Destination)) --engine (Join-Path $templateRoot 'Engine')
if($LASTEXITCODE -ne 0) {throw 'Game project creation failed.'}
