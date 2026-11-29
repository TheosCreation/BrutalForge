[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$schemaRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$compilerFolder=Join-Path $schemaRoot '.build/tools/flatbuffers-25.2.10'
$compiler=Join-Path $compilerFolder 'flatc.exe'
if(!(Test-Path -LiteralPath $compiler)) {
    New-Item -ItemType Directory -Force $compilerFolder | Out-Null
    $archive=Join-Path $compilerFolder 'flatc.zip'
    Invoke-WebRequest 'https://github.com/google/flatbuffers/releases/download/v25.2.10/Windows.flatc.binary.zip' -OutFile $archive
    if((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne 'BD9B3CB6BF5AB8009F1927B6E00207DB968C3D5C93E3BC215DAE084CC681249A') {throw 'The FlatBuffers compiler archive checksum does not match the pinned release.'}
    Expand-Archive -LiteralPath $archive -DestinationPath $compilerFolder -Force
}
& $compiler --csharp --gen-onefile -o (Join-Path $schemaRoot 'Engine/BrutalForge.Runtime/Documents/Generated') (Join-Path $schemaRoot 'Engine/BrutalForge.Runtime/Documents/Schemas/asset.fbs')
if($LASTEXITCODE -ne 0) {throw 'Asset schema generation failed.'}
