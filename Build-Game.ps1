[CmdletBinding()]
param([string]$Project='Games/YoureHereAgain/game.project.json',[switch]$SmokeTest,[switch]$Zip,[ValidateRange(1,1000)][int]$LevelCount,[string]$OutputDirectory,[string]$ApplicationIcon,[ValidateSet('win-x64','linux-x64')][string]$RuntimeIdentifier='win-x64',[string]$Configuration='Release')
$ErrorActionPreference='Stop'
$buildRoot=$PSScriptRoot
$buildHostOs=if([Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)) {'win'}
    elseif([Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Linux)) {'linux'}
    else {''}
$buildUserHome=if($buildHostOs -eq 'win' -and $env:USERPROFILE) {$env:USERPROFILE} else {$HOME}
$buildDotnetName=if($buildHostOs -eq 'win') {'dotnet.exe'} else {'dotnet'}
$buildDotnet=Join-Path (Join-Path $buildUserHome '.dotnet') $buildDotnetName
if(-not (Test-Path -LiteralPath $buildDotnet)) {$buildDotnet=(Get-Command dotnet -ErrorAction Stop).Source}
$buildHostArchitecture=if([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq [Runtime.InteropServices.Architecture]::X64) {'x64'} else {''}
$buildHostRuntimeIdentifier=if($buildHostOs -and $buildHostArchitecture) {"$buildHostOs-$buildHostArchitecture"} else {''}
if($SmokeTest -and $RuntimeIdentifier -ne $buildHostRuntimeIdentifier) {throw "-SmokeTest must run on the target platform ($RuntimeIdentifier); current platform is $buildHostRuntimeIdentifier."}
if($ApplicationIcon -and $RuntimeIdentifier -ne 'win-x64') {throw '-ApplicationIcon is supported only for win-x64 builds.'}
$buildProject=[IO.Path]::GetFullPath($Project)
if($buildProject.EndsWith('.json',[StringComparison]::OrdinalIgnoreCase)) {
    $buildManifest=Get-Content -LiteralPath $buildProject -Raw | ConvertFrom-Json
    $buildGame=[pscustomobject]@{id=$buildManifest.attributes.id;player=$buildManifest.data.player.attributes}
} else {
    [xml]$buildManifest=Get-Content -LiteralPath $buildProject -Raw
    $buildGame=$buildManifest.'game-project'
}
if($LevelCount -and $buildGame.id -ne 'youre-here-again') {throw '-LevelCount currently supports the YoureHereAgain campaign only.'}
$buildPlayer=[IO.Path]::GetFullPath((Join-Path (Split-Path $buildProject) $buildGame.player.project))
$buildAssembly=[IO.Path]::GetFileNameWithoutExtension($buildPlayer)
[xml]$buildPlayerManifest=Get-Content -LiteralPath $buildPlayer -Raw
$buildAssemblyNode=$buildPlayerManifest.SelectSingleNode('//AssemblyName')
if($buildAssemblyNode) {$buildAssembly=$buildAssemblyNode.InnerText}
$buildLabel=if($LevelCount) {"-first-$LevelCount-levels"} else {''}
$buildOutput=Join-Path (Join-Path $buildRoot 'artifacts') ($buildAssembly+$buildLabel+'-'+$RuntimeIdentifier+'-'+(Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
if($OutputDirectory) {
    $buildOutput=[IO.Path]::GetFullPath($OutputDirectory)
    if((Test-Path -LiteralPath $buildOutput) -and @(Get-ChildItem -LiteralPath $buildOutput -Force).Count) {throw 'Select a new or empty output directory for this build.'}
}
$buildPublishArguments=@('publish',$buildPlayer,'-c',$Configuration,'-r',$RuntimeIdentifier,'--self-contained','true','-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=false','-p:PublishTrimmed=false','-o',$buildOutput)
if($LevelCount) {$buildPublishArguments+='-p:SkipAssetCooking=true'}
if($ApplicationIcon) {$buildPublishArguments+=('-p:ApplicationIcon='+[IO.Path]::GetFullPath($ApplicationIcon))}
& $buildDotnet @buildPublishArguments
if($LASTEXITCODE -ne 0) {throw 'Player publish failed.'}
if($RuntimeIdentifier -eq 'linux-x64') {
    # Rename Linux executable to the conventional .x86_64 suffix.
    $buildOldExe=Join-Path $buildOutput $buildAssembly
    $buildNewExe=Join-Path $buildOutput ($buildAssembly+'.x86_64')
    if(Test-Path -LiteralPath $buildOldExe) {Rename-Item -LiteralPath $buildOldExe -NewName ($buildAssembly+'.x86_64'); Write-Host "Renamed Linux executable to $($buildAssembly).x86_64"}
}
if($RuntimeIdentifier -notlike 'win-*') {
    # Remove Windows-only native libraries that leak into cross-compiled builds.
    foreach($buildWindowsOnly in @('BrutalForge.ImGuizmo.dll')) {
        $buildLeak=Join-Path $buildOutput $buildWindowsOnly
        if(Test-Path -LiteralPath $buildLeak) {Remove-Item -LiteralPath $buildLeak; Write-Host "Removed Windows-only file: $buildWindowsOnly"}
    }
}
# Published content sits in <Assembly>_Data (see BrutalForgeArrangePlayerFolder); older layouts keep it beside the executable.
$buildContentRoot=Join-Path $buildOutput ($buildAssembly+'_Data')
if(-not (Test-Path -LiteralPath $buildContentRoot)) {$buildContentRoot=$buildOutput}
if($LevelCount) {
    & (Join-Path $buildRoot 'tools/Limit-CampaignBuild.ps1') -BuildDirectory $buildOutput -LevelCount $LevelCount -RuntimeIdentifier $RuntimeIdentifier
    $buildStaging=Join-Path $buildRoot ('.build/campaign-package-'+[guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path (Join-Path $buildStaging 'Assets') -Force | Out-Null
    $buildContent=[IO.Path]::GetFullPath((Join-Path $buildContentRoot 'Assets/Game'))
    if(-not $buildContent.StartsWith([IO.Path]::GetFullPath($buildOutput)+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {throw 'Content staging escaped the build directory.'}
    Move-Item -LiteralPath $buildContent -Destination (Join-Path $buildStaging 'Assets/Game')
    Copy-Item -LiteralPath (Join-Path $buildContentRoot 'game.project.json') -Destination $buildStaging
    # Project settings name build roots too (Player.json's Input Actions asset).
    $buildSettings=Join-Path $buildContentRoot 'ProjectSettings'
    if(Test-Path -LiteralPath $buildSettings) {Copy-Item -LiteralPath $buildSettings -Destination $buildStaging -Recurse}
    & $buildDotnet run --project (Join-Path $buildRoot 'Engine/BrutalForge.Cli/BrutalForge.Cli.csproj') -c Release -- package-assets (Join-Path $buildStaging 'game.project.json') $buildOutput
    if($LASTEXITCODE -ne 0) {throw "Limited campaign packaging failed; staging preserved at $buildStaging"}
    if($buildContentRoot -ne $buildOutput) {
        # package-assets writes beside the executable; move it into the data folder like the publish did.
        & $buildDotnet run --project (Join-Path $buildRoot 'Engine/BrutalForge.Cli/BrutalForge.Cli.csproj') -c Release -- arrange-player $buildOutput $buildAssembly $RuntimeIdentifier
        if($LASTEXITCODE -ne 0) {throw 'Arranging the limited campaign content failed.'}
    }
    & $buildDotnet run --project $buildPlayer -c PrefabPreviewBake -- --bake-prefab-previews (Join-Path $buildContentRoot 'Assets/Game')
    if($LASTEXITCODE -ne 0) {throw 'Tagged prefab preview baking failed.'}
    # The bake's compile cache is build scratch, not shipped content.
    $buildBakeCache=Join-Path $buildContentRoot '.cache'
    if(Test-Path -LiteralPath $buildBakeCache) {Remove-Item -LiteralPath $buildBakeCache -Recurse -Force}
    $buildUsageReport=Join-Path ($buildOutput.TrimEnd('\','/')+'_DoNotIncludeWhenShipping') 'asset-usage-report.json'
    if(Test-Path -LiteralPath $buildUsageReport) {
        $buildUsage=Get-Content -LiteralPath $buildUsageReport -Raw | ConvertFrom-Json
        $buildUsage.sourceRoot=[IO.Path]::GetFullPath((Join-Path (Split-Path $buildProject) 'Assets/Game'))
        $buildUsage | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $buildUsageReport -Encoding utf8NoBOM
    }
    $buildStagingRoot=[IO.Path]::GetFullPath((Join-Path $buildRoot '.build'))+[IO.Path]::DirectorySeparatorChar
    if(-not [IO.Path]::GetFullPath($buildStaging).StartsWith($buildStagingRoot,[StringComparison]::OrdinalIgnoreCase)) {throw 'Unexpected package staging directory.'}
    Remove-Item -LiteralPath $buildStaging -Recurse -Force
}
# Diagnostics (symbols, reports) sit beside the build folder, so uploading the folder never carries them.
$buildDiagnostics=$buildOutput.TrimEnd('\','/')+'_DoNotIncludeWhenShipping'
New-Item -ItemType Directory -Path $buildDiagnostics -Force | Out-Null
Get-ChildItem -LiteralPath $buildOutput -Filter '*.pdb' -File | ForEach-Object {
    Move-Item -LiteralPath $_.FullName -Destination $buildDiagnostics
}
$buildExecutableName=$buildAssembly
if($RuntimeIdentifier.StartsWith('win-',[StringComparison]::OrdinalIgnoreCase)) {$buildExecutableName+='.exe'}
elseif($RuntimeIdentifier -eq 'linux-x64') {$buildExecutableName=$buildAssembly+'.x86_64'}
$buildExecutable=Join-Path $buildOutput $buildExecutableName
if($buildGame.id -eq 'youre-here-again' -and (Test-Path -LiteralPath (Join-Path $buildRoot 'Porting/STATUS.md'))) {Copy-Item -LiteralPath (Join-Path $buildRoot 'Porting/STATUS.md') -Destination (Join-Path $buildDiagnostics 'MIGRATION-STATUS.md')}
if($SmokeTest) {
    & (Join-Path $buildRoot 'tools/Test-GameBuild.ps1') -BuildDirectory $buildOutput -GameId $buildGame.id -Executable $buildExecutableName
}

if($Zip) {
    Compress-Archive -LiteralPath $buildOutput -DestinationPath ($buildOutput+'.zip') -CompressionLevel Optimal
    if($RuntimeIdentifier -eq 'linux-x64') {
        # Windows filesystems have no Unix mode bits; preserve Linux executable permissions in the archive.
        Add-Type -AssemblyName System.IO.Compression
        $buildArchive=[IO.Compression.ZipFile]::Open(($buildOutput+'.zip'),[IO.Compression.ZipArchiveMode]::Update)
        try {
            foreach($buildEntry in $buildArchive.Entries) {
                if($buildEntry.Name -eq $buildExecutableName -or $buildEntry.Name -match '\.so(\.[0-9.]+)?$') {
                    $buildEntry.ExternalAttributes=0x81ED -shl 16
                }
            }
        } finally {$buildArchive.Dispose()}
    }
}
Write-Host "Standalone player: $buildExecutable"
