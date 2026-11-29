[CmdletBinding()]
param([string]$RiderHome, [switch]$Install)
$ErrorActionPreference='Stop'
# Windows PowerShell 5.1 does not load the zip API by default.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$pluginWorkspace=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if(-not $RiderHome) {
    $pluginHomeHint=Join-Path $env:LOCALAPPDATA 'JetBrains/Rider2026.3/.home'
    if(Test-Path -LiteralPath $pluginHomeHint) {$RiderHome=(Get-Content -LiteralPath $pluginHomeHint -Raw).Trim()}
    else {$RiderHome=Join-Path $env:LOCALAPPDATA 'Programs/Rider'}
}
$RiderHome=[IO.Path]::GetFullPath($RiderHome)
$pluginJava=Join-Path $RiderHome 'jbr/bin/java.exe'
$pluginJavac=Join-Path $RiderHome 'jbr/bin/javac.exe'
if(-not (Test-Path -LiteralPath $pluginJavac)) {throw 'Pass -RiderHome pointing to a Rider installation containing jbr/bin/javac.exe.'}
$pluginSource=Join-Path $PSScriptRoot 'BrutalForge.Rider'
$pluginBuild=Join-Path $pluginWorkspace ('.build/rider-plugin/'+[Guid]::NewGuid().ToString('N'))
$pluginClasses=Join-Path $pluginBuild 'classes'
$pluginTests=Join-Path $pluginBuild 'tests'
New-Item -ItemType Directory -Force -Path $pluginClasses,$pluginTests | Out-Null
$pluginClasspath=((Get-ChildItem -LiteralPath (Join-Path $RiderHome 'lib') -Filter '*.jar').FullName -join ';')
$pluginSources=@((Get-ChildItem -LiteralPath (Join-Path $pluginSource 'src') -Recurse -Filter '*.java').FullName)
$pluginArgs=Join-Path $pluginBuild 'javac.args'
# A response file avoids Windows command-line length limits.
$pluginCompilerArgs=@('--release','21','-proc:none','-classpath',('"'+$pluginClasspath.Replace('\','/')+'"'),'-d',('"'+$pluginClasses.Replace('\','/')+'"'))
$pluginCompilerArgs+=@($pluginSources | ForEach-Object {'"'+$_.Replace('\','/')+'"'})
[IO.File]::WriteAllLines($pluginArgs,$pluginCompilerArgs)
& $pluginJavac ('@'+$pluginArgs)
if($LASTEXITCODE -ne 0) {throw 'Rider plugin compilation failed.'}
$pluginTestSources=@((Get-ChildItem -LiteralPath (Join-Path $pluginSource 'tests') -Recurse -Filter '*.java').FullName)
& $pluginJavac --release 21 -proc:none -classpath $pluginClasses -d $pluginTests @pluginTestSources
if($LASTEXITCODE -ne 0) {throw 'Rider plugin test compilation failed.'}
& $pluginJava -classpath ($pluginClasses+';'+$pluginTests) com.brutalforge.rider.SolutionLayoutChecks
if($LASTEXITCODE -ne 0) {throw 'Rider plugin checks failed.'}
Copy-Item -Path (Join-Path $pluginSource 'resources/*') -Destination $pluginClasses -Recurse
$pluginPackage=Join-Path $pluginBuild 'package/BrutalForge/lib'
New-Item -ItemType Directory -Force -Path $pluginPackage | Out-Null
$pluginJar=Join-Path $pluginPackage 'brutalforge-rider.jar'
[IO.Compression.ZipFile]::CreateFromDirectory($pluginClasses,$pluginJar)
$pluginZip=Join-Path $pluginWorkspace '.build/BrutalForge.Rider.zip'
if(Test-Path -LiteralPath $pluginZip) {Remove-Item -LiteralPath $pluginZip}
[IO.Compression.ZipFile]::CreateFromDirectory((Join-Path $pluginBuild 'package'),$pluginZip)
Write-Host "Built $pluginZip"
if($Install) {
    $pluginProduct=Get-Content -LiteralPath (Join-Path $RiderHome 'product-info.json') -Raw | ConvertFrom-Json
    $pluginInstall=Join-Path $env:APPDATA ('JetBrains/'+$pluginProduct.dataDirectoryName+'/plugins/BrutalForge/lib')
    New-Item -ItemType Directory -Force -Path $pluginInstall | Out-Null
    Copy-Item -LiteralPath $pluginJar -Destination $pluginInstall -Force
    Write-Host "Installed into $pluginInstall. Restart Rider to load the plugin."
}
