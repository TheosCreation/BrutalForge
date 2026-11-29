[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$audioWorkspace=Split-Path $PSScriptRoot
$audioCache=Join-Path $audioWorkspace '.build/dependencies'
$audioNotices=Join-Path $audioWorkspace 'Engine/BrutalForge.Runtime/ThirdParty/OpenALSoft'
New-Item -ItemType Directory -Path $audioCache,$audioNotices -Force | Out-Null
function Get-VerifiedAudioFile([string]$Uri,[string]$Path,[string]$Expected) {
    Invoke-WebRequest -UseBasicParsing -Uri $Uri -OutFile $Path
    $audioHash=[Security.Cryptography.SHA256]::Create()
    try {$actual=[BitConverter]::ToString($audioHash.ComputeHash([IO.File]::ReadAllBytes($Path))).Replace('-','').ToLowerInvariant()} finally {$audioHash.Dispose()}
    if($actual -ne $Expected) {throw "Unexpected checksum for $Uri"}
}
$audioBinaryArchive=Join-Path $audioCache 'openal-soft-1.25.2-bin.zip'
Get-VerifiedAudioFile 'https://openal-soft.org/openal-binaries/openal-soft-1.25.2-bin.zip' $audioBinaryArchive '67a0c4b800bd860c93c04f38caf8cbe4875f9c84700ac430efc451f70e265434'
Get-VerifiedAudioFile 'https://openal-soft.org/openal-releases/openal-soft-1.25.2.tar.bz2' (Join-Path $audioNotices 'openal-soft-1.25.2.tar.bz2') '1dbaac44e7579d5bc8847ca8db4b2e8b9fd3961041f35ee20def4958301e1089'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$audioArchive=[IO.Compression.ZipFile]::OpenRead($audioBinaryArchive)
try {
    foreach($audioFile in @{
        'openal-soft-1.25.2-bin/bin/Win64/soft_oal.dll'=(Join-Path $audioWorkspace 'Engine/BrutalForge.Runtime/Native/win-x64/OpenAL32.dll')
        'openal-soft-1.25.2-bin/COPYING'=(Join-Path $audioNotices 'COPYING.txt')
    }.GetEnumerator()) {
        $audioEntry=$audioArchive.GetEntry($audioFile.Key)
        if($null -eq $audioEntry) {throw "Missing archive entry: $($audioFile.Key)"}
        $audioEntryStream=$audioEntry.Open();$audioOutput=[IO.File]::Create($audioFile.Value)
        try {$audioEntryStream.CopyTo($audioOutput)} finally {$audioEntryStream.Dispose();$audioOutput.Dispose()}
    }
} finally {$audioArchive.Dispose()}
Write-Host 'OpenAL Soft 1.25.2 runtime, license and corresponding source restored.'
