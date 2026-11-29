# Builds the engine and game script assemblies with XML doc files enabled, then generates
# the static Script Reference website into .build/ScriptReference. Usage: tools/Build-ScriptReference.ps1
param(
    [string]$Configuration = "ScriptDocs",
    [string]$Out = ".build/ScriptReference"
)
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")

dotnet build Engine/BrutalForge.Runtime/BrutalForge.Runtime.csproj -c $Configuration -v quiet
if ($LASTEXITCODE -ne 0) { throw "Engine runtime build failed." }
dotnet build tools/ScriptReference/ScriptReference.csproj -c $Configuration -v quiet
if ($LASTEXITCODE -ne 0) { throw "Script reference generator build failed." }

# Reflection needs the full dependency graph next to the assembly, so publish (which copies package dlls).
dotnet publish Engine/BrutalForge.Runtime/BrutalForge.Runtime.csproj -c $Configuration -v quiet
if ($LASTEXITCODE -ne 0) { throw "Engine runtime publish failed." }

$engineDll = ".build/bin/BrutalForge.Runtime/$Configuration/net10.0/publish/BrutalForge.Runtime.dll"
$toolDll = ".build/bin/ScriptReference/$Configuration/net10.0/ScriptReference.dll"
foreach ($path in $engineDll, $toolDll) {
    if (-not (Test-Path $path)) { throw "Expected build output missing: $path" }
}
dotnet $toolDll --out $Out --title "BrutalForge Script Reference" $engineDll
if ($LASTEXITCODE -ne 0) { throw "Script reference generation failed." }
Write-Host "Open $Out/index.html to browse the reference."
