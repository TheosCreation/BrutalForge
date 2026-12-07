[CmdletBinding()]
param(
    # The game's game.project.json (or its folder).
    [Parameter(Mandatory)][string]$Project,
    # Folder that receives <AssemblyName>.apk (or .aab).
    [Parameter(Mandatory)][string]$Output,
    # apk installs directly on devices; aab (Android App Bundle) is what Google Play takes.
    [ValidateSet('apk','aab')]
    [string]$Format='apk',
    # android-arm64 for devices, android-x64 for the emulator.
    [ValidateSet('android-arm64','android-x64')]
    [string]$RuntimeIdentifier='android-arm64',
    # The Android package name (Play Console's). Defaults to the game's ProjectSettings/Android.json "applicationId", then
    # com.brutalforge.<project id>.
    [string]$ApplicationId,
    # Where Android build support is installed (tools/Install-AndroidBuildSupport.ps1).
    [string]$BuildSupport=(Join-Path $env:LOCALAPPDATA 'BrutalForge/BuildSupport/Android'),
    # Reuse the content cooked by the previous build (faster when only code or the Android project changed).
    [switch]$SkipPublish,
    # Marks the app debuggable so `adb shell run-as <package>` can reach its files (test builds only; Play rejects it).
    [switch]$Debuggable,
    # Play's versionCode; every upload needs a higher one. Defaults to ProjectSettings/Android.json "versionCode", then the
    # leading number of the game version.
    [int]$VersionCode
)
# Builds a game's Android player (.apk):
#   1. publishes the desktop player to get its cooked <AssemblyName>_Data folder (the same content every platform ships);
#   2. builds the engine's Android native libraries (tools/Build-Natives.ps1);
#   3. generates an Android head project in .build/android/<AssemblyName> whose activity runs the player's entry point,
#      with the content as APK assets under Content/ (listed in Content/files.txt) and the native libraries;
#   4. publishes it as an APK or App Bundle and copies it to $Output. It is signed with the game's upload key when one is
#      set up (tools/New-AndroidSigningKey.ps1, or the editor's Android Signing window), otherwise with the Android debug
#      key (fine for testing on your own devices; Google Play needs the upload key).
# Progress lines start with "[step]" so the editor can show them.
$ErrorActionPreference='Stop'
$engineRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

$installed=Join-Path $BuildSupport 'installed.json'
if(-not (Test-Path $installed)) {throw 'Android build support is not installed. Install it from the editor (File > Build Player > Install Android Build Support) or run tools/Install-AndroidBuildSupport.ps1.'}
$support=Get-Content $installed -Raw | ConvertFrom-Json

if(Test-Path $Project -PathType Container) {$Project=Join-Path $Project 'game.project.json'}
$Project=[IO.Path]::GetFullPath($Project)
$gameRoot=Split-Path $Project
$game=Get-Content $Project -Raw | ConvertFrom-Json
$playerProject=[IO.Path]::GetFullPath((Join-Path $gameRoot $game.data.player.attributes.project))
$title=if($game.attributes.name) {$game.attributes.name} else {Split-Path $gameRoot -Leaf}
$id=if($game.attributes.id) {$game.attributes.id} else {Split-Path $gameRoot -Leaf}
$androidSettings=Join-Path $gameRoot 'ProjectSettings/Android.json'
$android=if(Test-Path $androidSettings) {Get-Content $androidSettings -Raw | ConvertFrom-Json} else {$null}
if(-not $ApplicationId -and $android) {$ApplicationId=$android.applicationId}
if(-not $ApplicationId) {$ApplicationId='com.brutalforge.' + (($id.ToLowerInvariant() -replace '[^a-z0-9_]','_') -replace '^([0-9])','_$1')}
if($ApplicationId -notmatch '^[a-zA-Z][a-zA-Z0-9_]*(\.[a-zA-Z][a-zA-Z0-9_]*)+$') {throw "'$ApplicationId' is not a valid Android package name."}
$displayVersion=if($game.attributes.version) {"$($game.attributes.version)"} else {'1'}
if(-not $VersionCode -and $android -and $android.versionCode) {$VersionCode=[int]$android.versionCode}
if(-not $VersionCode) {$VersionCode=if($displayVersion -match '^\d+') {[int]$Matches[0]} else {1}}
if($VersionCode -lt 1) {$VersionCode=1}
$versionCode=$VersionCode

$assemblyName=(& dotnet msbuild $playerProject -getProperty:AssemblyName -nologo).Trim()
if($LASTEXITCODE -ne 0 -or -not $assemblyName) {throw "Cannot read the AssemblyName of $playerProject."}
$cli=Join-Path $engineRoot 'Engine/BrutalForge.Cli/BrutalForge.Cli.csproj'
function Invoke-Cli {
    & dotnet run --project $cli -c Release -v quiet -- @args
    if($LASTEXITCODE -ne 0) {throw "BrutalForge.Cli $($args[0]) failed."}
}
$work=Join-Path $engineRoot ".build/android/$assemblyName"
$head=Join-Path $work 'head'
$player=Join-Path $work 'player'
New-Item -ItemType Directory -Force -Path $work,$head | Out-Null

if($SkipPublish -and (Test-Path (Join-Path $player "${assemblyName}_Data"))) {
    Write-Host "[step] Reusing the cooked player content"
} else {
Write-Host "[step] Building and cooking the player content"
# Framework-dependent and not single-file: only the cooked <AssemblyName>_Data folder is used, the managed assemblies come
# from the head project's reference to the player.
if(Test-Path $player) {Remove-Item $player -Recurse -Force}
& dotnet publish $playerProject -c Release -r linux-x64 --self-contained false -p:PublishSingleFile=false -o $player -nologo -v minimal
if($LASTEXITCODE -ne 0) {throw 'Publishing the player failed.'}
}
$data=Join-Path $player "${assemblyName}_Data"
if(-not (Test-Path $data)) {throw "The published player has no ${assemblyName}_Data folder."}

Write-Host "[step] Packing the content"
$content=Join-Path $head 'Assets/Content'
# Desktop native libraries (Plugins/<architecture>, and those inside staged plugin packages) are of no use on Android,
# and the Android build rejects stray .so files; the APK carries its own natives.
# Plugins are staged again below, for Android.
& robocopy $data $content /MIR /NFL /NDL /NJH /NJS /NP /XD (Join-Path $data 'Plugins') .cache .editor /XF *.so *.so.* *.dylib | Out-Null
if($LASTEXITCODE -ge 8) {throw "Copying the content failed (robocopy exit code $LASTEXITCODE)."}
$global:LASTEXITCODE=0
# /MIR leaves excluded files an earlier copy made; remove them.
Get-ChildItem $content -Recurse -File -Include *.so,*.so.*,*.dylib | Remove-Item -Force
# Build caches and editor data (the prefab preview bake's) are not content.
Get-ChildItem $content -Recurse -Directory -Include .cache,.editor | Sort-Object FullName -Descending | Remove-Item -Recurse -Force
# Only plugins that declare this platform (plugin.json "platforms") ship; Steamworks, for one, is desktop-only.
if(Test-Path (Join-Path $content 'Plugins')) {Remove-Item (Join-Path $content 'Plugins') -Recurse -Force}
Write-Host "[step] Staging plugins for $RuntimeIdentifier"
Invoke-Cli package-plugins $Project $content $RuntimeIdentifier
Get-ChildItem (Join-Path $content 'Plugins') -Recurse -File -Include *.so,*.so.*,*.dylib -ErrorAction SilentlyContinue | Remove-Item -Force
# A plugin's android folder is build input for the head project (below), not content.
Get-ChildItem (Join-Path $content 'Plugins') -Recurse -Directory -Filter android -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force
$files=Get-ChildItem $content -Recurse -File | Where-Object Name -ne 'files.txt' |
    ForEach-Object {$_.FullName.Substring($content.Length + 1).Replace('\','/')} | Sort-Object
# aapt2 leaves names starting with '.', folders starting with '_' and *~ files out of the APK: list only what ships.
$ignored=@($files | Where-Object {$_ -match '(^|/)\.' -or $_ -match '(^|/)_[^/]*/' -or $_ -match '~$'})
if($ignored.Count -gt 0) {
    Write-Warning "Left out of the APK (Android does not package names starting with '.', or folders starting with '_'): $($ignored -join ', ')"
    $files=$files | Where-Object {$ignored -notcontains $_}
}
# The list doubles as the unpack stamp: it changes when the content changes, which makes the app unpack again.
$stamp=Get-ChildItem $content -Recurse -File | Where-Object Name -ne 'files.txt' | Measure-Object Length -Sum
$lines=@("# $(($stamp.Sum)) bytes, built $((Get-Date).ToUniversalTime().ToString('o'))") + $files
[IO.File]::WriteAllText((Join-Path $content 'files.txt'), ($lines -join "`n") + "`n")

Write-Host "[step] Building the native libraries for $RuntimeIdentifier"
& (Join-Path $PSScriptRoot 'Build-Natives.ps1') -RuntimeIdentifier $RuntimeIdentifier -NdkRoot $support.ndk -SdkRoot $support.sdk
$natives=Join-Path $engineRoot ".build/natives/$RuntimeIdentifier"
$abi=@{'android-arm64'='arm64-v8a';'android-x64'='x86_64'}[$RuntimeIdentifier]

Write-Host "[step] Generating the Android project"
function Xml([string]$text) {[Security.SecurityElement]::Escape($text)}
function CSharp([string]$text) {$text.Replace('\','\\').Replace('"','\"')}
$androidHost=Join-Path $engineRoot 'Engine/BrutalForge.Android/BrutalForge.Android.csproj'

# Plugins add Android code through an "android" folder in their package (enabled plugins that declare this platform only):
#   *.targets   imported into the head project, e.g. a reference to the plugin's Android assembly and the Java libraries it
#               binds (Google Play Games);
#   Resources/  copied into the head's Android resources as bf_<plugin id>_<file>. {{<settings>.json:<property>}} in a
#               resource is replaced with that value from the game's ProjectSettings (XML-escaped).
$pluginImports=@()
$headResources=Join-Path $head 'Resources'
Get-ChildItem $headResources -Recurse -File -Filter 'bf_*' -ErrorAction SilentlyContinue | Remove-Item -Force
$lockPath=Join-Path $gameRoot 'Packages/packages.lock.json'
$pluginLock=if(Test-Path $lockPath) {Get-Content $lockPath -Raw | ConvertFrom-Json} else {$null}
foreach($entry in @($pluginLock.plugins | Where-Object {$_.enabled})) {
    $pluginRoot=Join-Path $gameRoot "Packages/Installed/$($entry.id)/$($entry.version)"
    $pluginAndroid=Join-Path $pluginRoot 'android'
    if(-not (Test-Path $pluginAndroid)) {continue}
    $pluginManifest=Get-Content (Join-Path $pluginRoot 'plugin.json') -Raw | ConvertFrom-Json
    if($pluginManifest.platforms -and $pluginManifest.platforms -notcontains $RuntimeIdentifier) {continue}
    Write-Host "[step] Adding Android code from $($pluginManifest.name)"
    $pluginImports+=Get-ChildItem $pluginAndroid -File -Filter *.targets | ForEach-Object FullName
    $pluginResourceRoot=Join-Path $pluginAndroid 'Resources'
    if(Test-Path $pluginResourceRoot) {
        $prefix='bf_' + ($entry.id.ToLowerInvariant() -replace '[^a-z0-9_]','_') + '_'
        foreach($resource in Get-ChildItem $pluginResourceRoot -Recurse -File) {
            $folder=Join-Path $headResources (Split-Path $resource.FullName.Substring($pluginResourceRoot.Length + 1))
            New-Item -ItemType Directory -Force -Path $folder | Out-Null
            $text=[regex]::Replace([IO.File]::ReadAllText($resource.FullName), '\{\{([A-Za-z0-9_.-]+\.json):([A-Za-z0-9_]+)\}\}', {
                param($match)
                $settingsPath=Join-Path $gameRoot "ProjectSettings/$($match.Groups[1].Value)"
                $value=if(Test-Path $settingsPath) {(Get-Content $settingsPath -Raw | ConvertFrom-Json).($match.Groups[2].Value)} else {$null}
                if(-not $value) {throw "$($pluginManifest.name) needs '$($match.Groups[2].Value)' in ProjectSettings/$($match.Groups[1].Value) for Android builds."}
                [Security.SecurityElement]::Escape("$value")
            })
            [IO.File]::WriteAllText((Join-Path $folder ($prefix + $resource.Name)), $text)
        }
    }
}
$importLines=($pluginImports | ForEach-Object {"  <Import Project=`"$(Xml $_)`" />"}) -join "`n"
if($pluginImports.Count -gt 0) {
    # Plugin Java bindings (Xamarin.* assemblies): the Android SDK patches them (FixAbstractMethods) after ReadyToRun has
    # compiled them, and patching precompiled code fails (XALNS7015 "Writing mixed-mode assemblies is not supported").
    # Keep them as IL; composite ReadyToRun ignores exclusions, so compile per assembly.
    $importLines=@"
  <PropertyGroup>
    <PublishReadyToRunComposite>false</PublishReadyToRunComposite>
  </PropertyGroup>
  <Target Name="KeepJavaBindingsIL" BeforeTargets="_PrepareForReadyToRunCompilation">
    <ItemGroup>
      <PublishReadyToRunExclude Include="@(ResolvedFileToPublish->'%(Filename)%(Extension)')" Condition="`$([System.String]::Copy('%(Filename)').StartsWith('Xamarin.'))" />
    </ItemGroup>
  </Target>
$importLines
"@
}
$csproj=@"
<Project Sdk="Microsoft.NET.Sdk">
  <!-- Generated by tools/Build-Android.ps1; rebuilt on every Android build. -->
  <PropertyGroup>
    <TargetFramework>net10.0-android</TargetFramework>
    <SupportedOSPlatformVersion>24</SupportedOSPlatformVersion>
    <OutputType>Exe</OutputType>
    <RootNamespace>BrutalForge.AndroidHead</RootNamespace>
    <AssemblyName>$(Xml $assemblyName).Android</AssemblyName>
    <ApplicationId>$(Xml $ApplicationId)</ApplicationId>
    <ApplicationTitle>$(Xml $title)</ApplicationTitle>
    <ApplicationVersion>$versionCode</ApplicationVersion>
    <ApplicationDisplayVersion>$(Xml $displayVersion)</ApplicationDisplayVersion>
    <AndroidPackageFormat>$Format</AndroidPackageFormat>
    <!-- Scenes, components and settings are found by reflection, which trimming would break. -->
    <PublishTrimmed>false</PublishTrimmed>
    <RunAOTCompilation>false</RunAOTCompilation>
    <AndroidEnableProfiledAot>false</AndroidEnableProfiledAot>
    <!-- CoreCLR, the runtime and JIT players use on desktop. Mono's arm64 JIT miscompiled span code in the engine
         (SIGSEGV decoding WAV audio on a Snapdragon 8 Elite phone). -->
    <UseMonoRuntime>false</UseMonoRuntime>
    <!-- The Android SDK's CoreCLR packaging fails on symbol files (ResolvedSymbols without DestinationSubPath). -->
    <DebugType>none</DebugType>
    <!-- Marshal methods skip the activity base class in BrutalForge.Android (UnsatisfiedLinkError: n_onCreate). -->
    <AndroidEnableMarshalMethods>false</AndroidEnableMarshalMethods>
    <!-- The head runs the player's entry point; the player is built for no runtime. -->
    <ValidateExecutableReferencesMatchSelfContained>false</ValidateExecutableReferencesMatchSelfContained>
    <NoWarn>`$(NoWarn);NU1701;CA1416;XA4211</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$(Xml $androidHost)" />
    <ProjectReference Include="$(Xml $playerProject)" GlobalPropertiesToRemove="RuntimeIdentifier;SelfContained" />
    <AndroidNativeLibrary Include="$(Xml $natives)/*.so" Abi="$abi" />
  </ItemGroup>
$importLines
</Project>
"@
$manifest=@"
<?xml version="1.0" encoding="utf-8"?>
<manifest xmlns:android="http://schemas.android.com/apk/res/android">
  <uses-feature android:glEsVersion="0x00030000" android:required="true" />
  <!-- Web requests: bug reports, leaderboards and other online services. -->
  <uses-permission android:name="android.permission.INTERNET" />
  <uses-permission android:name="android.permission.ACCESS_NETWORK_STATE" />
  <uses-feature android:name="android.hardware.touchscreen" android:required="false" />
  <uses-feature android:name="android.hardware.gamepad" android:required="false" />
  <application android:label="$(Xml $title)" android:icon="@mipmap/ic_launcher" android:roundIcon="@mipmap/ic_launcher" android:allowBackup="true" android:isGame="true" android:appCategory="game" android:hardwareAccelerated="true"$(if($Debuggable){' android:debuggable="true"'}) />
</manifest>
"@
# Firebase Test Lab Game Loop scenarios: ProjectSettings/Android.json "testLoopScenarios" is a list of player argument
# lists (scenario 1 is the first), e.g. [["--map", "Assets/Game/Levels/1.Basic_Movement/level.json.bfbin"]]; paths are
# relative to the unpacked content folder. "testLoopSeconds" sets how long each run lasts (default 120).
$testLoopCases=@()
$scenarioNumber=0
foreach($scenario in @($android.testLoopScenarios | Where-Object {$_ -ne $null})) {
    $scenarioNumber++
    $testLoopCases+="            $scenarioNumber => [$((@($scenario) | ForEach-Object {'"' + (CSharp "$_") + '"'}) -join ', ')],"
}
$testLoopSeconds=if($android.testLoopSeconds) {[int]$android.testLoopSeconds} else {120}
$testLoopMembers=@"

    protected override int TestLoopSeconds => $testLoopSeconds;

    protected override string[] TestLoopArguments(int scenario) => scenario switch
    {
$($testLoopCases -join "`n")
        _ => []
    };
"@
$activity=@"
// Generated by tools/Build-Android.ps1; rebuilt on every Android build.
using System.Reflection;
using Android.App;
using Android.Content.PM;

namespace BrutalForge.AndroidHead;

[Activity(Label = "$(CSharp $title)", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask,
    Theme = "@android:style/Theme.Black.NoTitleBar.Fullscreen", ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.UiMode | ConfigChanges.Density)]
[IntentFilter([BrutalForge.Android.BrutalForgeActivity.TestLoopAction], Categories = ["android.intent.category.DEFAULT"], DataMimeType = "application/javascript")]
public sealed class MainActivity : BrutalForge.Android.BrutalForgeActivity
{
    protected override string ContentFolderName => "$(CSharp $assemblyName)_Data";
$testLoopMembers

    protected override void RunPlayer(string[] args)
    {
        var entry = Assembly.Load("$(CSharp $assemblyName)").EntryPoint ?? throw new InvalidOperationException("The player has no entry point.");
        var result = entry.Invoke(null, BindingFlags.DoNotWrapExceptions, null, entry.GetParameters().Length == 0 ? null : [args], null);
        if (result is Task task)
            task.GetAwaiter().GetResult();
    }
}
"@
function Write-IfChanged([string]$Path,[string]$Text) {
    if(-not (Test-Path $Path) -or [IO.File]::ReadAllText($Path) -ne $Text) {[IO.File]::WriteAllText($Path, $Text)}
}
Write-Host "[step] Writing the launcher icon"
$fallbackIcon=Join-Path $engineRoot 'Engine/BrutalForge.Editor/Branding/engine-icon.png'
if(Test-Path $fallbackIcon) {Invoke-Cli android-icons $Project (Join-Path $head 'Resources') $fallbackIcon}
else {Invoke-Cli android-icons $Project (Join-Path $head 'Resources')}
$headProject=Join-Path $head "$assemblyName.Android.csproj"
Write-IfChanged $headProject $csproj
Write-IfChanged (Join-Path $head 'AndroidManifest.xml') $manifest
Write-IfChanged (Join-Path $head 'MainActivity.cs') $activity

# Signing: the game's upload key when set up (its password is stored encrypted for this Windows user), else debug.
$signingArguments=@()
$signing=Join-Path $env:APPDATA "BrutalForge/AndroidSigning/$id/signing.json"
if(Test-Path $signing) {
    $key=Get-Content $signing -Raw | ConvertFrom-Json
    if(-not (Test-Path $key.keystore)) {throw "The signing keystore $($key.keystore) is missing. Restore it from your backup, or set up signing again."}
    Add-Type -AssemblyName System.Security
    $protected=[Convert]::FromBase64String($key.password)
    $env:BF_ANDROID_SIGNING_PASSWORD=[Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect($protected, $null, 'CurrentUser'))
    $signingArguments=@('-p:AndroidKeyStore=true', "-p:AndroidSigningKeyStore=$($key.keystore)", "-p:AndroidSigningKeyAlias=$($key.alias)",
        '-p:AndroidSigningStorePass=env:BF_ANDROID_SIGNING_PASSWORD', '-p:AndroidSigningKeyPass=env:BF_ANDROID_SIGNING_PASSWORD')
    Write-Host "[step] Building the $Format (signed with upload key '$($key.alias)')"
} else {
    Write-Host "[step] Building the $Format (signed with the Android debug key)"
}
$packageDir=Join-Path $work 'package'
if(Test-Path $packageDir) {Remove-Item $packageDir -Recurse -Force}
try {
    & dotnet publish $headProject -c Release -f net10.0-android -r $RuntimeIdentifier -o $packageDir -nologo -v minimal `
        "-p:AndroidSdkDirectory=$($support.sdk)" "-p:JavaSdkDirectory=$($support.jdk)" -p:DebugType=none @signingArguments
    if($LASTEXITCODE -ne 0) {throw "Building the $Format failed."}
} finally {
    Remove-Item Env:BF_ANDROID_SIGNING_PASSWORD -ErrorAction SilentlyContinue
}
$package=Get-ChildItem $packageDir -Filter "*-Signed.$Format" | Select-Object -First 1
if(-not $package) {throw "No signed $Format in $packageDir."}
New-Item -ItemType Directory -Force -Path $Output | Out-Null
$target=Join-Path $Output "$assemblyName.$Format"
Copy-Item $package.FullName $target -Force
Write-Host "[step] Built $target"

# Google Play's native debug symbols (App bundle explorer > Downloads > Native debug symbols): the engine's native
# libraries before stripping, as <abi>/lib*.so, so crash reports show function names.
$symbols=Join-Path $engineRoot ".build/natives/$RuntimeIdentifier-symbols"
if($Format -eq 'aab' -and (Test-Path $symbols)) {
    $staging=Join-Path $work 'symbols'
    if(Test-Path $staging) {Remove-Item $staging -Recurse -Force}
    New-Item -ItemType Directory -Force -Path (Join-Path $staging $abi) | Out-Null
    $shipped=Get-ChildItem $natives -Filter '*.so' | ForEach-Object Name
    Get-ChildItem $symbols -Filter '*.so' | Where-Object Name -in $shipped | Copy-Item -Destination (Join-Path $staging $abi)
    $symbolZip=Join-Path $Output "$assemblyName.native-debug-symbols.zip"
    if(Test-Path $symbolZip) {Remove-Item $symbolZip -Force}
    # Not Compress-Archive: Windows PowerShell writes '' into entry names, and Google Play rejects the file
    # ("Validation of uploaded file failed"). Entries must be <abi>/<library>.so.
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zip=[IO.Compression.ZipFile]::Open($symbolZip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach($library in Get-ChildItem (Join-Path $staging $abi) -File) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $library.FullName, "$abi/$($library.Name)", [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally {$zip.Dispose()}
    Write-Host "[step] Native debug symbols: $symbolZip"
}
