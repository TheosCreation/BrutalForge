[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$gizmoRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../Engine/BrutalForge.Runtime/Native/ImGuizmo'))
$gizmoBuild=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../.build/ImGuizmo'))
New-Item -ItemType Directory -Force -Path $gizmoBuild | Out-Null
$gizmoPackage=Join-Path $env:USERPROFILE '.nuget/packages/ahwoo.brutal.imgui.native/2026.10.3/runtimes/win-x64/native/imgui.dll'
if(-not (Test-Path $gizmoPackage)) {throw "BRUTAL ImGui native DLL was not found: $gizmoPackage"}
$gizmoVswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$gizmoCmakeCommand=Get-Command cmake.exe -ErrorAction SilentlyContinue
$gizmoCmake=$gizmoCmakeCommand.Source
if(-not $gizmoCmake) {
    if(-not (Test-Path $gizmoVswhere)) {throw 'CMake was not found on PATH, and Visual Studio Installer could not be found.'}
    $gizmoCmake=& $gizmoVswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find '**/CMake/bin/cmake.exe' | Select-Object -First 1
}
if(-not $gizmoCmake -or -not (Test-Path $gizmoCmake)) {throw 'CMake is required to build the editor ImGuizmo bridge. Install CMake or the Visual Studio CMake tools component.'}
$gizmoDumpbin=& $gizmoVswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'VC/Tools/MSVC/**/bin/Hostx64/x64/dumpbin.exe' | Select-Object -First 1
if(-not $gizmoDumpbin) {throw 'Visual Studio C++ build tools are required to build the editor ImGuizmo bridge.'}
$gizmoExports=& $gizmoDumpbin /exports $gizmoPackage
if($LASTEXITCODE -ne 0) {throw 'Cannot read BRUTAL ImGui exports.'}
$gizmoNames=@($gizmoExports | ForEach-Object {if($_ -match '^\s+\d+\s+[A-Fa-f0-9]+\s+[A-Fa-f0-9]+\s+(\S+)') {$gizmoSymbol=$Matches[1];if($gizmoSymbol -match '^\?GImGui@@') {$gizmoSymbol+' DATA'}else {$gizmoSymbol}}})
$gizmoDef=Join-Path $gizmoBuild 'imgui.def'
[IO.File]::WriteAllLines($gizmoDef,@('LIBRARY imgui.dll','EXPORTS')+$gizmoNames)
& $gizmoCmake -S $gizmoRoot -B $gizmoBuild -G 'Visual Studio 17 2022' -A x64 "-DIMGUI_DEF=$gizmoDef"
if($LASTEXITCODE -ne 0) {throw 'ImGuizmo configure failed.'}
& $gizmoCmake --build $gizmoBuild --config Release
if($LASTEXITCODE -ne 0) {throw 'ImGuizmo build failed.'}
