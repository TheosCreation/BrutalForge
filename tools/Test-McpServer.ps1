[CmdletBinding()]
param([string]$Configuration='AttackValidation',[switch]$TestWrites,[switch]$EditorSmoke)
$ErrorActionPreference='Stop'
$repository=Split-Path $PSScriptRoot
$server=Join-Path $repository ".build/bin/BrutalForge.Mcp/$Configuration/net10.0/BrutalForge.Mcp.dll"
$project=Join-Path $repository 'Games/YoureHereAgain/game.project.json'
if($TestWrites) {
    $fixtureRoot=Join-Path $repository ('.build/McpTests/'+[guid]::NewGuid().ToString('N'))
    $fixtureAssets=Join-Path $fixtureRoot 'Assets'
    New-Item -ItemType Directory -Path $fixtureAssets -Force | Out-Null
    $project=Join-Path $fixtureRoot 'game.project.json'
    $manifest=@{
        format='brutalforge.asset';version=1;kind='game-project';attributes=@{name='MCP Write Test';version='1'}
        entities=@{};components=@{};data=@{
            assets=@{tag='assets';order=0;attributes=@{root='Assets'};children=@{}}
            player=@{tag='player';order=1;attributes=@{project='Player/Test.csproj'};children=@{}}
            scenes=@{tag='scenes';order=2;attributes=@{};children=@{
                scene=@{tag='scene';order=0;attributes=@{id='main';name='Main';path='Assets/Main.scene.json';enabled='true'};children=@{}}
            }}
        }
    }
    $manifest | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $project -Encoding utf8NoBOM
    $fixtureScene=Join-Path $fixtureAssets 'Main.scene.json'
    @{
        format='brutalforge.asset';version=1;kind='assets';attributes=@{version='1'}
        entities=@{};components=@{};data=@{}
    } | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $fixtureAssets 'assets.json') -Encoding utf8NoBOM
    @{
        format='brutalforge.asset';version=1;kind='scene';attributes=@{name='MCP Test';version='1'}
        entities=@{probe=@{parentId=$null;order=0;attributes=@{name='Before MCP Edit';active='true'};data=@{}}}
        components=@{};data=@{}
    } | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $fixtureScene -Encoding utf8NoBOM
    $originalBytes=[IO.File]::ReadAllBytes($fixtureScene)
}
$start=[Diagnostics.ProcessStartInfo]::new('dotnet')
$start.UseShellExecute=$false
$start.RedirectStandardInput=$true
$start.RedirectStandardOutput=$true
$start.RedirectStandardError=$true
$start.CreateNoWindow=$true
$start.ArgumentList.Add($server)
$start.ArgumentList.Add('--project')
$start.ArgumentList.Add($project)
if($TestWrites) {$start.ArgumentList.Add('--allow-writes')}
$process=[Diagnostics.Process]::Start($start)
$errors=$process.StandardError.ReadToEndAsync()
$script:requestId=0
function Request($method,$parameters) {
    $script:requestId++
    $id=$script:requestId
    $process.StandardInput.WriteLine((@{jsonrpc='2.0';id=$id;method=$method;params=$parameters} | ConvertTo-Json -Depth 30 -Compress))
    $process.StandardInput.Flush()
    while($true) {
        $line=$process.StandardOutput.ReadLineAsync()
        if(-not $line.Wait(15000)) {throw "Timed out waiting for $method"}
        if($null -eq $line.Result) {throw "Server closed stdout during $method"}
        $response=$line.Result | ConvertFrom-Json
        if($response.id -eq $id) {return $response}
    }
}
try {
    $initialized=Request 'initialize' @{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='BrutalForge regression';version='1.0'}}
    if($initialized.error -or -not $initialized.result.protocolVersion) {throw 'MCP initialization failed'}
    $process.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $process.StandardInput.Flush()
    $tools=Request 'tools/list' @{}
    foreach($name in @('project_info','list_assets','inspect_scene','inspect_entity','component_template','rename_entity')) {
        if($name -notin $tools.result.tools.name) {throw "Missing tool: $name"}
    }
    $info=Request 'tools/call' @{name='project_info';arguments=@{}}
    if($info.result.isError) {throw ('Project info failed: '+($info.result | ConvertTo-Json -Depth 20))}
    $projectInfo=$info.result.content[0].text | ConvertFrom-Json
    if($projectInfo.WritesEnabled -ne [bool]$TestWrites -or $projectInfo.LiveEditorConnected) {throw 'Incorrect server capabilities'}
    if(-not $TestWrites) {
        $assets=Request 'tools/call' @{name='list_assets';arguments=@{limit=2}}
        if($assets.result.isError) {throw 'Asset catalog inspection failed'}
    }
    $scene=Request 'tools/call' @{name='inspect_scene';arguments=@{path=$projectInfo.Scenes[0].Path;limit=2}}
    if($scene.result.isError) {throw ('Scene inspection failed: '+($scene.result.content | ConvertTo-Json))}
    if($TestWrites) {
        $before=$scene.result.content[0].text | ConvertFrom-Json
        $changed=Request 'tools/call' @{name='rename_entity';arguments=@{path=$fixtureScene;entityId='probe';name='Changed Through MCP';expectedSha256=$before.Sha256}}
        if($changed.result.isError) {throw ('MCP rename failed: '+($changed.result | ConvertTo-Json -Depth 20))}
        $saved=$changed.result.content[0].text | ConvertFrom-Json
        if(-not [Linq.Enumerable]::SequenceEqual[byte]($originalBytes,[IO.File]::ReadAllBytes($saved.Backup))) {throw 'Backup differs from original bytes'}
        $entity=Request 'tools/call' @{name='inspect_entity';arguments=@{path=$fixtureScene;entityId='probe'}}
        if($entity.result.isError -or $entity.result.content[0].text -notmatch 'Changed Through MCP') {throw 'Saved entity rename was not readable'}
        $stale=Request 'tools/call' @{name='rename_entity';arguments=@{path=$fixtureScene;entityId='probe';name='Stale edit';expectedSha256=$before.Sha256}}
        if(-not $stale.result.isError) {throw 'Stale-hash mutation was accepted'}
        if((Get-FileHash -LiteralPath $fixtureScene -Algorithm SHA256).Hash -ne $saved.Sha256) {throw 'Rejected edit modified the file'}
        Write-Host "MCP write checks passed: rename, engine reload, exact backup, stale-hash rejection. Fixture: $project"
        if($EditorSmoke) {
            $editor=Join-Path $repository ".build/bin/BrutalForge.Editor/$Configuration/net10.0/BrutalForge.Editor.dll"
            & dotnet $editor --project $project --smoke-test
            if($LASTEXITCODE -ne 0) {throw 'Editor could not open the MCP-edited fixture'}
        }
    }
    $outside=Request 'tools/call' @{name='inspect_scene';arguments=@{path='../game.project.json'}}
    if(-not $outside.result.isError) {throw 'Path traversal was accepted'}
    $rename=Request 'tools/call' @{name='rename_entity';arguments=@{path=$projectInfo.Scenes[0].Path;entityId='unused';name='test';expectedSha256='invalid'}}
    if(-not $rename.result.isError) {throw 'Server accepted invalid mutation'}
    Write-Host 'MCP integration checks passed: handshake, tool schemas, saved scene reads, path boundary, invalid mutation rejection, clean protocol stdout.'
}
finally {
    $process.StandardInput.Close()
    if(-not $process.WaitForExit(5000)) {$process.Kill($true)}
    Write-Verbose $errors.GetAwaiter().GetResult()
    $process.Dispose()
}
