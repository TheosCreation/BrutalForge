[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$output = Join-Path $root '.build/EngineRelease'
$name = "BrutalForge-$Version-win-x64"
$zip = Join-Path $output "$name.zip"
$sourceName = "BrutalForge-$Version-source"
$sourceZip = Join-Path $output "$sourceName.zip"
if (@($zip, "$zip.sha256", $sourceZip, "$sourceZip.sha256") | Where-Object { Test-Path -LiteralPath $_ }) {
    throw "Release output already exists for $Version under $output."
}
$work = Join-Path $root ('.build/er-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$sdk = Join-Path $work 'sdk'
New-Item -ItemType Directory -Path $sdk -Force | Out-Null

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed (exit $LASTEXITCODE)." }
}

# Include the tracked engine repository. Local games, plugin checkouts and build
# output are outside that file list.
$files = & git -C $root -c core.quotePath=false ls-files
if ($LASTEXITCODE -ne 0) { throw 'Could not enumerate the SDK files.' }
foreach ($file in $files) {
    $target = Join-Path $sdk $file
    New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $target
}


# Build inside the isolated SDK so publishing cannot pull in the local plugin registry.
$cli = Join-Path $sdk 'bin/cli'
$editor = Join-Path $sdk 'bin/editor'
foreach ($tool in @(
    @{ Project = 'Engine/BrutalForge.Cli/BrutalForge.Cli.csproj'; Output = $cli },
    @{ Project = 'Engine/BrutalForge.Editor/BrutalForge.Editor.csproj'; Output = $editor }
)) {
    Invoke-Dotnet publish (Join-Path $sdk $tool.Project) -c Release -r win-x64 --self-contained false '-p:SkipPluginRegistry=true' -o $tool.Output
}

Copy-Item -LiteralPath $cli -Destination (New-Item -ItemType Directory -Path (Join-Path $editor 'Tools')).FullName -Recurse
$Version | Set-Content -LiteralPath (Join-Path $editor 'ReleaseVersion.txt') -Encoding Ascii
$binarySdk = (New-Item -ItemType Directory -Path (Join-Path $editor 'Sdk')).FullName
Copy-Item -LiteralPath (Join-Path $sdk '.build/bin/BrutalForge.Generators/Release/netstandard2.0/BrutalForge.Generators.dll') -Destination $binarySdk
$cooking = Get-Content -LiteralPath (Join-Path $sdk 'Engine/BrutalForge.AssetCooking.targets') -Raw
$cooking.Replace('../bin/cli/BrutalForge.Cli.dll', '../Tools/cli/BrutalForge.Cli.dll') |
    Set-Content -LiteralPath (Join-Path $binarySdk 'BrutalForge.AssetCooking.targets')

function Write-SdkProps([string]$publish, [string]$relative, [string]$props, [string[]]$dataFolders) {
    $lines = [Collections.Generic.List[string]]::new()
    $lines.Add('<Project>')
    $lines.Add('  <ItemGroup>')
    $content = [Collections.Generic.List[string]]::new()
    $rootPath = '$(MSBuildThisFileDirectory)' + $relative
    foreach ($dll in Get-ChildItem -LiteralPath $publish -File -Filter '*.dll') {
        if ($dll.Name -eq 'BrutalForge.Cli.dll') { continue }
        $path = $rootPath + [Security.SecurityElement]::Escape($dll.Name)
        try {
            $null = [Reflection.AssemblyName]::GetAssemblyName($dll.FullName)
            $lines.Add("    <Reference Include=`"$path`" />")
        } catch [BadImageFormatException] {
            $content.Add("    <Content Include=`"$path`" Link=`"$($dll.Name)`" />")
        }
    }
    $lines.Add('    <Analyzer Include="$(MSBuildThisFileDirectory)BrutalForge.Generators.dll" Condition="''$(BrutalForgeGenerateSchema)'' == ''true''" />')
    $lines.Add('  </ItemGroup>')
    $lines.Add('  <ItemGroup Condition="''$(OutputType)'' != ''Library''">')
    foreach ($folder in $dataFolders) {
        $path = "$rootPath$folder/**/*"
        $content.Add("    <Content Include=`"$path`" Link=`"$folder/%(RecursiveDir)%(Filename)%(Extension)`" />")
    }
    foreach ($item in $content) {
        $lines.Add($item.Replace(' />', ' CopyToOutputDirectory="PreserveNewest" CopyToPublishDirectory="PreserveNewest" />'))
    }
    $lines.Add('  </ItemGroup>')
    $lines.Add('  <Target Name="CheckBrutalForgeSdkPlatform" BeforeTargets="PrepareForBuild" Condition="''$(RuntimeIdentifier)'' != '''' and ''$(RuntimeIdentifier)'' != ''win-x64''">')
    $lines.Add('    <Error Text="This BrutalForge SDK targets Windows x64." />')
    $lines.Add('  </Target>')
    $lines.Add('</Project>')
    $lines | Set-Content -LiteralPath (Join-Path $binarySdk $props)
}

Write-SdkProps $cli '../Tools/cli/' 'Runtime.props' @('Shaders', 'Branding', 'ThirdParty')
Write-SdkProps $editor '../' 'Editor.props' @('Shaders', 'Branding', 'ThirdParty', 'PluginRegistry')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'EngineRelease.README.md') -Destination (Join-Path $editor 'README.md')
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $editor 'LICENSE.txt')

if (!(Test-Path -LiteralPath (Join-Path $editor 'PluginRegistry/registries.json'))) {
    throw 'The editor build did not include its default plugin registries.'
}

# Archive only published editor files and tracked engine repository files, respectively.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$editorArchive = Join-Path $work 'editor-archive'
$sourceArchive = Join-Path $work 'source-archive'
New-Item -ItemType Directory -Path $editorArchive, $sourceArchive -Force | Out-Null
Move-Item -LiteralPath $editor -Destination (Join-Path $editorArchive $name)
$sourceTree = Join-Path $sourceArchive $sourceName
New-Item -ItemType Directory -Path $sourceTree | Out-Null
foreach ($file in $files) {
    $target = Join-Path $sourceTree $file
    New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $sdk $file) -Destination $target
}
$editorCandidate = Join-Path $work "$name.zip"
$sourceCandidate = Join-Path $work "$sourceName.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($editorArchive, $editorCandidate)
[IO.Compression.ZipFile]::CreateFromDirectory($sourceArchive, $sourceCandidate)

$extracted = Join-Path $work 'Extracted'
[IO.Compression.ZipFile]::ExtractToDirectory($editorCandidate, $extracted)
$installedEditor = Join-Path $extracted $name
$game = Join-Path $work 'Sample Game'
Invoke-Dotnet (Join-Path $installedEditor 'Tools/cli/BrutalForge.Cli.dll') new SampleGame $game
Invoke-Dotnet build (Join-Path $game 'SampleGame.slnx') -c Debug -v quiet
$player = Join-Path $work 'Published Game'
Invoke-Dotnet publish (Join-Path $game 'Player/SampleGame.Player.csproj') -c Release -r win-x64 --self-contained false -o $player -v quiet
Invoke-Dotnet (Join-Path $player 'SampleGame.Player.dll') --scene-test

New-Item -ItemType Directory -Path $output -Force | Out-Null
foreach ($candidate in @($editorCandidate, $sourceCandidate)) {
    $archiveName = Split-Path -Leaf $candidate
    $archive = Join-Path $output $archiveName
    Move-Item -LiteralPath $candidate -Destination $archive
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $archiveName" | Set-Content -LiteralPath "$archive.sha256" -Encoding Ascii
    Write-Host "Release archive: $archive"
}
