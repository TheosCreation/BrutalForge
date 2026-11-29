# Builds one plugin from its plugin.json and writes <id>-<version>.bfplugin plus its catalog entry
# into Engine/PackageRegistry. Works for any plugin laid out like Templates/Plugin:
#   Plugins/<Area>/<Name>/<Name>.csproj + plugin.json, optional sibling Plugins/<Area>/<Name>.Editor/<Name>.Editor.csproj.
# Packaged files: plugin.json, entryAssembly, editorAssembly, any NOTICE*/LICENSE* beside plugin.json, and the optional
# "packageFiles" list in plugin.json: NuGet dependency assemblies or native (C/C++) libraries the plugin needs,
# each looked up in the build output first, then relative to the plugin folder, and stored by file name.
# Usage: tools/Build-PluginPackage.ps1 -Plugin Plugins/Terrain/BrutalForge.Terrain [-InstallProject Games/MyGame]
param(
    [Parameter(Mandatory)][string]$Plugin,
    [string]$Configuration = 'Debug',
    [string]$InstallProject = ''
)
$ErrorActionPreference = 'Stop'
$workspace = Split-Path $PSScriptRoot -Parent
$source = (Resolve-Path -LiteralPath $(if ([IO.Path]::IsPathRooted($Plugin)) { $Plugin } else { Join-Path $workspace $Plugin })).Path
$name = Split-Path $source -Leaf
$manifestPath = Join-Path $source 'plugin.json'
if (-not (Test-Path -LiteralPath $manifestPath)) { throw "No plugin.json in $source." }
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if (-not $manifest.id -or -not $manifest.version -or -not $manifest.entryAssembly) { throw "$manifestPath needs id, version and entryAssembly." }

# The editor project references the runtime project, so building it builds both.
$editorProject = Join-Path (Split-Path $source -Parent) "$name.Editor/$name.Editor.csproj"
$project = if ($manifest.editorAssembly -and (Test-Path -LiteralPath $editorProject)) { $editorProject } else { Join-Path $source "$name.csproj" }
& dotnet build $project -c $Configuration -p:SkipPluginRegistry=true --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "$name build failed." }
$binary = Join-Path $workspace ".build/bin/$([IO.Path]::GetFileNameWithoutExtension($project))/$Configuration/net10.0"

$files = [ordered]@{ 'plugin.json' = $manifestPath }
foreach ($assembly in @($manifest.entryAssembly, $manifest.editorAssembly) | Where-Object { $_ }) {
    $path = Join-Path $binary $assembly
    if (-not (Test-Path -LiteralPath $path)) { throw "Built assembly missing: $path" }
    $files[$assembly] = $path
}
Get-ChildItem -LiteralPath $source -File | Where-Object { $_.Name -like 'NOTICE*' -or $_.Name -like 'LICENSE*' } |
    ForEach-Object { $files[$_.Name] = $_.FullName }
foreach ($extra in @($manifest.packageFiles) | Where-Object { $_ }) {
    $path = @((Join-Path $binary $extra), (Join-Path $source $extra)) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $path) { throw "packageFiles entry not found in $binary or $source`: $extra" }
    $files[[IO.Path]::GetFileName($extra)] = (Resolve-Path -LiteralPath $path).Path
}

$registry = Join-Path $workspace 'Engine/PackageRegistry'
New-Item -ItemType Directory -Force $registry | Out-Null
$archive = Join-Path $registry "$($manifest.id)-$($manifest.version).bfplugin"
Add-Type -AssemblyName System.IO.Compression
$stream = [IO.File]::Create($archive + '.pending')
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        # Sorted names and a fixed timestamp keep the archive (and its catalog hash) reproducible.
        foreach ($file in ($files.Keys | Sort-Object)) {
            $entry = $zip.CreateEntry($file, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $output = $entry.Open()
            try { $bytes = [IO.File]::ReadAllBytes($files[$file]); $output.Write($bytes, 0, $bytes.Length) }
            finally { $output.Dispose() }
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
Move-Item -LiteralPath ($archive + '.pending') -Destination $archive -Force

# Insert or replace this plugin's entry in the catalog, leaving the other entries untouched.
$catalogPath = Join-Path $registry 'catalog.json'
$catalogText = if (Test-Path -LiteralPath $catalogPath) { [IO.File]::ReadAllText($catalogPath) } else { "{`n  `"version`": 1,`n  `"plugins`": [`n  ]`n}`n" }
$manifest | Add-Member downloadUrl ([IO.Path]::GetFileName($archive)) -Force
$manifest | Add-Member sha256 (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -Force
$entryJson = $manifest | ConvertTo-Json -Depth 10
$pattern = '(?s)\{[^{}]*"id"\s*:\s*"' + [regex]::Escape($manifest.id) + '"[^{}]*\}'
if ([regex]::IsMatch($catalogText, $pattern)) {
    $catalogText = [regex]::Replace($catalogText, $pattern, [System.Text.RegularExpressions.MatchEvaluator] { param($match) $entryJson })
} else {
    $end = $catalogText.LastIndexOf(']')
    $separator = if ($catalogText.Substring(0, $end).TrimEnd().EndsWith('[')) { '' } else { ',' }
    $catalogText = $catalogText.Insert($end, $separator + [Environment]::NewLine + $entryJson + [Environment]::NewLine)
}
[IO.File]::WriteAllText($catalogPath, $catalogText, [Text.UTF8Encoding]::new($false))

if ($InstallProject) {
    $installed = Join-Path (Resolve-Path -LiteralPath $InstallProject).Path "Packages/Installed/$($manifest.id)/$($manifest.version)"
    New-Item -ItemType Directory -Force $installed | Out-Null
    foreach ($file in $files.Keys) { Copy-Item -LiteralPath $files[$file] -Destination (Join-Path $installed $file) -Force }
    Write-Host "Installed $($manifest.id) $($manifest.version) into $installed"
}
Write-Host "$($manifest.name) package: $archive"
