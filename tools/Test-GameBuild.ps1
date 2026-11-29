[CmdletBinding()]
param([Parameter(Mandatory)][string]$BuildDirectory,[string]$GameId='youre-here-again',[string]$Executable='YoureHereAgain.exe')
$ErrorActionPreference='Stop'
$testBuild=[IO.Path]::GetFullPath($BuildDirectory)
# Content is in <name>_Data in current builds, beside the executable in older ones.
$testContent=Join-Path $testBuild ([IO.Path]::GetFileNameWithoutExtension($Executable)+'_Data')
if(-not (Test-Path -LiteralPath $testContent)) {$testContent=$testBuild}
$testGameData=Join-Path ([IO.Path]::GetTempPath()) ('YoureHereAgain-smoke-'+[guid]::NewGuid().ToString('N'))
function Invoke-PublishedSmoke([string[]]$PlayerArguments) {
    $testStart=[Diagnostics.ProcessStartInfo]::new((Join-Path $testBuild $Executable))
    $testStart.WorkingDirectory=[IO.Path]::GetTempPath()
    $testStart.UseShellExecute=$false;$testStart.CreateNoWindow=$true
    # Smoke runs save; keep that out of the developer's real saves in local app data.
    $testStart.Environment['YOUREHEREAGAIN_GAME_DATA']=$testGameData
    $testStart.RedirectStandardOutput=$true;$testStart.RedirectStandardError=$true
    foreach($argument in $PlayerArguments) {$testStart.ArgumentList.Add($argument)}
    $testProcess=[Diagnostics.Process]::Start($testStart)
    try {
        $testOutput=$testProcess.StandardOutput.ReadToEndAsync()
        $testErrors=$testProcess.StandardError.ReadToEndAsync()
        $testProcess.WaitForExit()
        Write-Host $testOutput.Result
        if($testErrors.Result) {Write-Host $testErrors.Result}
        if($testProcess.ExitCode -ne 0) {throw "Published player smoke test failed ($($testProcess.ExitCode)): $($PlayerArguments -join ' ')"}
        if(($testOutput.Result+"`n"+$testErrors.Result) -match 'Load failed:|Could not load level:') {throw 'The published player reported a level loading failure.'}
        if($GameId -eq 'youre-here-again' -and $testOutput.Result -notlike '*Render smoke test passed (120 frames).*') {throw 'The published player exited without completing its render smoke test.'}
    } finally {$testProcess.Dispose()}
}
if($GameId -eq 'youre-here-again') {
    Invoke-PublishedSmoke @('--campaign','--smoke-test','--no-audio')
    Invoke-PublishedSmoke @('--campaign','--smoke-test','--loading-smoke-test','--no-audio')
    $testContents=Join-Path $testContent 'BUILD-CONTENTS.json'
    $testLevels=if(Test-Path -LiteralPath $testContents) {(Get-Content -LiteralPath $testContents -Raw | ConvertFrom-Json).levels.path} else {@('Levels/1.Basic_Movement/level.json')}
    foreach($testLevel in $testLevels) {
        Invoke-PublishedSmoke @('--campaign','--map',(Join-Path $testContent ('Assets/Game/'+$testLevel)),'--smoke-test','--no-audio')
    }
} else {
    Invoke-PublishedSmoke @('--scene-test')
    Invoke-PublishedSmoke @('--smoke-test')
}
if((Get-ChildItem -LiteralPath $testBuild -File | Where-Object { $_.Name -in @('BrutalForge.Editor.dll','YoureHereAgain.Editor.dll') }).Count -gt 0) {throw 'Editor launcher assembly leaked into the player; embedded creator tools must use the shared Authoring libraries.'}
if(Test-Path -LiteralPath (Join-Path $testContent 'asset-settings.json')) {throw 'Obsolete asset-settings.json was included in the standalone player.'}
# Unity-style top level: the executable and the data folder only (diagnostics sit beside the build).
if($testContent -ne $testBuild) {
    $testLoose=@(Get-ChildItem -LiteralPath $testBuild -Force | Where-Object { $_.Name -notin @($Executable,(Split-Path $testContent -Leaf)) })
    if($testLoose.Count) {throw "Loose files beside the executable: $($testLoose.Name -join ', ')"}
}
if(Test-Path -LiteralPath $testGameData) {Remove-Item -LiteralPath $testGameData -Recurse -Force}
Write-Host 'Published build verification passed.'
