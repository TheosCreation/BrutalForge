[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$Archive)

$ErrorActionPreference = 'Stop'
$archivePath = (Resolve-Path -LiteralPath $Archive).Path
$name = [IO.Path]::GetFileNameWithoutExtension($archivePath)
if ($name -cnotmatch '^BrutalForge-(\d+\.\d+\.\d+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?)-win-x64$') {
    throw 'Choose a BrutalForge Windows x64 editor ZIP.'
}
$version = $Matches[1]
$output = Split-Path -Parent $archivePath
$setupName = "$name-setup"
if (Test-Path -LiteralPath (Join-Path $output "$setupName.exe")) { throw 'Installer output already exists.' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$work = Join-Path $root ('.build/is-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $work | Out-Null

# Use a pinned copy of the official compiler in portable mode.
$compilerSetup = Join-Path $work 'innosetup.exe'
Invoke-WebRequest 'https://github.com/jrsoftware/issrc/releases/download/is-6_5_4/innosetup-6.5.4.exe' -OutFile $compilerSetup
if ((Get-FileHash -LiteralPath $compilerSetup).Hash -ne 'fa73bf47a4da250d185d07561c2bfda387e5e20db77e4570004cf6a133cc10b1') {
    throw 'Inno Setup compiler download checksum mismatch.'
}
$compiler = Join-Path $work 'compiler'
$arguments = @('/PORTABLE=1', '/CURRENTUSER', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=`"$compiler`"")
$install = Start-Process -FilePath $compilerSetup -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
if ($install.ExitCode -ne 0) { throw "Could not unpack Inno Setup (exit $($install.ExitCode))." }

$payload = Join-Path $work 'payload'
[IO.Compression.ZipFile]::ExtractToDirectory($archivePath, $payload)
$editor = Join-Path $payload $name
if (!(Test-Path -LiteralPath (Join-Path $editor 'BrutalForge.Editor.exe')) -or
    (Get-Content -LiteralPath (Join-Path $editor 'ReleaseVersion.txt') -Raw).Trim() -cne $version) {
    throw 'The editor ZIP does not match the installer version.'
}
New-Item -ItemType File -Path (Join-Path $editor 'Installed.txt') | Out-Null
& (Join-Path $compiler 'ISCC.exe') "/DReleaseVersion=$version" "/DEditorPath=$editor" "/O$work" "/F$setupName" (Join-Path $PSScriptRoot 'BrutalForgeInstaller.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
$setup = Join-Path $output "$setupName.exe"
Move-Item -LiteralPath (Join-Path $work "$setupName.exe") -Destination $setup
$hash = (Get-FileHash -LiteralPath $setup).Hash.ToLowerInvariant()
"$hash  $setupName.exe" | Set-Content -LiteralPath "$setup.sha256" -Encoding Ascii
Write-Host "Installer: $setup"
