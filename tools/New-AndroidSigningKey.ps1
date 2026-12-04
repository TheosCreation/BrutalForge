[CmdletBinding()]
param(
    # The game's game.project.json (or its folder).
    [Parameter(Mandatory)][string]$Project,
    # Alias of the key inside the keystore.
    [string]$Alias='upload',
    # Certificate owner, e.g. "CN=Your Name, O=Your Studio, C=NZ". Required when creating a key.
    [string]$DistinguishedName,
    # Use this existing keystore (for example one you already upload to Google Play with) instead of creating one.
    [string]$Keystore,
    # Where Android build support is installed (its JDK provides keytool).
    [string]$BuildSupport=(Join-Path $env:LOCALAPPDATA 'BrutalForge/BuildSupport/Android')
)
# Sets up the key tools/Build-Android.ps1 signs a game's Android builds with (Google Play calls it the upload key).
# The password comes from the BF_ANDROID_KEY_PASSWORD environment variable (the editor sets it), or is asked for. It is
# stored encrypted for the current Windows user (DPAPI) in %APPDATA%\BrutalForge\AndroidSigning\<project id>\signing.json,
# next to the new keystore. Back the keystore and its password up: Google Play only accepts updates signed with the same
# upload key (a lost upload key can be reset through Play Console support, which takes days).
$ErrorActionPreference='Stop'
if(Test-Path $Project -PathType Container) {$Project=Join-Path $Project 'game.project.json'}
$game=Get-Content ([IO.Path]::GetFullPath($Project)) -Raw | ConvertFrom-Json
$id=if($game.attributes.id) {$game.attributes.id} else {Split-Path (Split-Path ([IO.Path]::GetFullPath($Project))) -Leaf}
$installed=Join-Path $BuildSupport 'installed.json'
if(-not (Test-Path $installed)) {throw 'Android build support is not installed; its JDK provides keytool.'}
$keytool=Join-Path (Get-Content $installed -Raw | ConvertFrom-Json).jdk 'bin/keytool.exe'
if(-not (Test-Path $keytool)) {throw "keytool was not found at $keytool. Repair Android build support."}

if(-not $env:BF_ANDROID_KEY_PASSWORD) {
    $secure=Read-Host 'Keystore password' -AsSecureString
    $env:BF_ANDROID_KEY_PASSWORD=[Runtime.InteropServices.Marshal]::PtrToStringUni([Runtime.InteropServices.Marshal]::SecureStringToGlobalAllocUnicode($secure))
}
if($env:BF_ANDROID_KEY_PASSWORD.Length -lt 6) {throw 'The keystore password must have at least 6 characters.'}

$folder=Join-Path $env:APPDATA "BrutalForge/AndroidSigning/$id"
New-Item -ItemType Directory -Force -Path $folder | Out-Null
try {
    if($Keystore) {
        $Keystore=[IO.Path]::GetFullPath($Keystore)
        if(-not (Test-Path $Keystore)) {throw "$Keystore does not exist."}
        & $keytool -list -keystore $Keystore -alias $Alias -storepass:env BF_ANDROID_KEY_PASSWORD | Out-Null
        if($LASTEXITCODE -ne 0) {throw "The keystore has no key '$Alias', or the password is wrong."}
    } else {
        if(-not $DistinguishedName) {throw 'Give the certificate owner (-DistinguishedName "CN=Your Name, O=Your Studio, C=NZ").'}
        $Keystore=Join-Path $folder 'upload.keystore'
        # Never replace a key: builds signed with it could no longer be updated.
        if(Test-Path $Keystore) {throw "$Keystore already exists. Use it with -Keystore, or move it away first (keep a backup)."}
        & $keytool -genkeypair -storetype PKCS12 -keystore $Keystore -alias $Alias -keyalg RSA -keysize 4096 -validity 10950 `
            -dname $DistinguishedName -storepass:env BF_ANDROID_KEY_PASSWORD -keypass:env BF_ANDROID_KEY_PASSWORD
        if($LASTEXITCODE -ne 0) {throw 'Creating the key failed.'}
    }
    Add-Type -AssemblyName System.Security
    $protected=[Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($env:BF_ANDROID_KEY_PASSWORD), $null, 'CurrentUser')
    [ordered]@{ keystore=$Keystore; alias=$Alias; password=[Convert]::ToBase64String($protected) } | ConvertTo-Json |
        Set-Content (Join-Path $folder 'signing.json') -Encoding UTF8
    $fingerprint=(& $keytool -list -v -keystore $Keystore -alias $Alias -storepass:env BF_ANDROID_KEY_PASSWORD) -match 'SHA256:' | Select-Object -First 1
    Write-Host "[step] Android builds of $id are now signed with '$Alias' from $Keystore"
    if($fingerprint) {Write-Host "Certificate $($fingerprint.Trim())"}
    Write-Host "Back up $Keystore and its password somewhere safe: Google Play only accepts updates signed with this key."
} finally {
    Remove-Item Env:BF_ANDROID_KEY_PASSWORD -ErrorAction SilentlyContinue
}
