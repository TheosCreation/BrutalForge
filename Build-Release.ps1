[CmdletBinding()]
param([switch]$SmokeTest)
& (Join-Path $PSScriptRoot 'Build-Game.ps1') -SmokeTest:$SmokeTest
