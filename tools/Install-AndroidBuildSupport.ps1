[CmdletBinding()]
param(
    # Where build support lives; the editor and tools/Build-Android.ps1 look here.
    [string]$Root=(Join-Path $env:LOCALAPPDATA 'BrutalForge/BuildSupport/Android')
)
# Installs what building Android players needs, without touching system-wide tools:
#   - the .NET Android workload (dotnet workload install android), if missing;
#   - an Android SDK and a Java JDK in $Root/sdk and $Root/jdk (the workload's InstallAndroidDependencies target);
#   - the Android NDK in $Root/android-ndk-<version> and, without CMake on PATH, the SDK's CMake (for the engine's native
#     libraries, tools/Build-Natives.ps1).
# Re-running it repairs or updates an install. Progress lines start with "[step]" so the editor can show them.
$ErrorActionPreference='Stop'
$ndkVersion='r27c'
$cmakeVersion='3.22.1'
$repoRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
New-Item -ItemType Directory -Force -Path $Root | Out-Null
$sdk=Join-Path $Root 'sdk'
$jdk=Join-Path $Root 'jdk'
$downloads=Join-Path $Root 'downloads'
New-Item -ItemType Directory -Force -Path $downloads | Out-Null

$project=Join-Path $repoRoot 'Engine/BrutalForge.Android/BrutalForge.Android.csproj'
function Install-Dependencies {
    $script:dependencyOutput=& dotnet build $project -t:InstallAndroidDependencies -f net10.0-android "-p:AndroidSdkDirectory=$sdk" "-p:JavaSdkDirectory=$jdk" `
        -p:AcceptAndroidSDKLicenses=True -v minimal -nologo 2>&1 | Out-String
    $script:dependencyOutput | Write-Host
    $LASTEXITCODE
}

Write-Host '[step] Installing the Android SDK and Java JDK'
# "dotnet workload list" also shows workloads Visual Studio installed for another SDK feature band, which the active
# SDK cannot use, so the build itself is the test: NETSDK1147 means the active SDK lacks the workload.
$exit=Install-Dependencies
if($exit -ne 0 -and $dependencyOutput -match 'NETSDK1147') {
    Write-Host '[step] Installing the .NET Android workload for the active .NET SDK'
    & dotnet workload install android
    if($LASTEXITCODE -ne 0) {
        # The workload goes into the .NET install folder (Program Files): ask Windows for administrator rights once.
        Write-Host '[step] Installing the .NET Android workload as administrator (accept the Windows prompt)'
        try {
            $elevated=Start-Process dotnet -ArgumentList 'workload','install','android' -Verb RunAs -Wait -PassThru
            $workloadExit=$elevated.ExitCode
        } catch {$workloadExit=1}
        if($workloadExit -ne 0) {throw 'Installing the .NET Android workload failed. Run "dotnet workload install android" from an administrator terminal, then install Android build support again.'}
    }
    Write-Host '[step] Installing the Android SDK and Java JDK'
    $exit=Install-Dependencies
}
if($exit -ne 0) {throw 'Installing the Android SDK and JDK failed.'}

# CMake builds the engine's Android native libraries (tools/Build-Natives.ps1); the SDK's copy is used when none is on PATH.
if(-not (Get-Command cmake.exe -ErrorAction SilentlyContinue) -and -not (Test-Path (Join-Path $sdk "cmake/$cmakeVersion/bin/cmake.exe"))) {
    Write-Host "[step] Installing CMake $cmakeVersion"
    $sdkmanager=Get-ChildItem (Join-Path $sdk 'cmdline-tools') -Directory -ErrorAction SilentlyContinue | Sort-Object Name |
        ForEach-Object {Join-Path $_.FullName 'bin/sdkmanager.bat'} | Where-Object {Test-Path $_} | Select-Object -Last 1
    if(-not $sdkmanager) {throw 'The Android SDK has no sdkmanager; install Android build support again.'}
    $env:JAVA_HOME=$jdk
    ('y' + [Environment]::NewLine) * 20 | & $sdkmanager "--sdk_root=$sdk" "cmake;$cmakeVersion" | Out-Host
    if($LASTEXITCODE -ne 0) {throw "Installing CMake $cmakeVersion failed."}
}

$ndk=Join-Path $Root "android-ndk-$ndkVersion"
if(-not (Test-Path (Join-Path $ndk 'build/cmake/android.toolchain.cmake'))) {
    Write-Host "[step] Downloading the Android NDK $ndkVersion"
    $zip=Join-Path $downloads "android-ndk-$ndkVersion-windows.zip"
    if(-not (Test-Path $zip)) {
        Invoke-WebRequest "https://dl.google.com/android/repository/android-ndk-$ndkVersion-windows.zip" -OutFile "$zip.part"
        Move-Item "$zip.part" $zip -Force
    }
    Write-Host "[step] Unpacking the Android NDK $ndkVersion"
    Expand-Archive $zip -DestinationPath $Root -Force
}

$state=[ordered]@{ sdk=$sdk; jdk=$jdk; ndk=$ndk; installed=(Get-Date).ToString('o') }
$state | ConvertTo-Json | Set-Content (Join-Path $Root 'installed.json') -Encoding UTF8
Write-Host "[step] Android build support is installed in $Root"
