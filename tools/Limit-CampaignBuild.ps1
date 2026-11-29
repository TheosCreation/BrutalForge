[CmdletBinding()]
param([Parameter(Mandatory)][string]$BuildDirectory,[Parameter(Mandatory)][ValidateRange(1,1000)][int]$LevelCount,[ValidateSet('win-x64','linux-x64')][string]$RuntimeIdentifier='win-x64')
$ErrorActionPreference='Stop'
$limitedBuild=[IO.Path]::GetFullPath($BuildDirectory)
$limitedBuildRoot=$limitedBuild+[IO.Path]::DirectorySeparatorChar
$limitedExecutables=if($RuntimeIdentifier -eq 'win-x64') {@('YoureHereAgain.exe')} else {@('YoureHereAgain.x86_64','YoureHereAgain')}
if(-not @($limitedExecutables | Where-Object {Test-Path -LiteralPath (Join-Path $limitedBuild $_)}).Count) {throw 'Publish the standalone player before filtering its campaign.'}
# Content is in YoureHereAgain_Data in current builds, beside the executable in older ones.
$limitedContent=Join-Path $limitedBuild 'YoureHereAgain_Data'
if(-not (Test-Path -LiteralPath $limitedContent)) {$limitedContent=$limitedBuild}
$limitedRoot=Join-Path $limitedContent 'Assets/Game'
function Read-LimitedJson([string]$Path) {Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable}
function Save-LimitedJson([string]$Path,$Value) {$Value | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $Path -Encoding utf8NoBOM}
$limitedCampaignPath=Join-Path $limitedRoot 'campaign.json'
$limitedCampaign=Read-LimitedJson $limitedCampaignPath
$limitedCatalogPath=Join-Path $limitedRoot 'assets.json'
$limitedCatalog=Read-LimitedJson $limitedCatalogPath
$limitedManagerAsset=@($limitedCatalog.data.Values | Where-Object {$_.tag -eq 'asset' -and $_.attributes.name -eq 'GameManager' -and $_.attributes.type -eq 'Engine.GameObject' -and $_.attributes.source -like '*/Managers/GameManager.prefab'})
if($limitedManagerAsset.Count -ne 1) {throw 'Could not identify the campaign GameManager prefab.'}
$limitedManagerPath=Join-Path $limitedRoot $limitedManagerAsset[0].attributes.path
$limitedManager=Read-LimitedJson $limitedManagerPath
$limitedManagerComponent=@($limitedManager.components.Values | Where-Object {$_.attributes.type -eq 'GameManager'})[0]
if(-not $limitedManagerComponent -or [int]$limitedManagerComponent.data['field:levelList.Array.size'].value -lt $LevelCount) {throw 'The campaign has fewer levels than requested.'}
$limitedIds=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$limitedLevels=@(for($levelIndex=0;$levelIndex -lt $LevelCount;$levelIndex++) {
    $levelId=$limitedManagerComponent.data["field:levelList.Array.data[$levelIndex].scene.guid"].value
    $level=@($limitedCampaign.data.Values | Where-Object {$_.tag -eq 'scene' -and $_.attributes.id -eq $levelId})
    if($level.Count -ne 1) {throw "Campaign scene is missing or ambiguous: $levelId"}
    $null=$limitedIds.Add($levelId)
    [ordered]@{id=$levelId;name=$level[0].attributes.name;path=$level[0].attributes.path}
})
foreach($fieldKey in @($limitedManagerComponent.data.Keys)) {
    if($fieldKey -match '^field:levelList\.Array\.data\[(\d+)\]' -and [int]$Matches[1] -ge $LevelCount) {$limitedManagerComponent.data.Remove($fieldKey)}
}
$limitedManagerComponent.data['field:levelList.Array.size'].value=[string]$LevelCount
Save-LimitedJson $limitedManagerPath $limitedManager
$limitedFolders=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($level in $limitedLevels) {$null=$limitedFolders.Add(($level.path -split '/')[1])}
foreach($support in @('BootStrap','MainMenu')) {$null=$limitedFolders.Add($support)}
foreach($entryKey in @($limitedCampaign.data.Keys)) {
    $entry=$limitedCampaign.data[$entryKey]
    if($entry.tag -eq 'scene' -and -not $limitedIds.Contains($entry.attributes.id) -and $entry.attributes.name -notin @('BootStrap','MainMenu')) {$limitedCampaign.data.Remove($entryKey)}
}
foreach($entryKey in @($limitedCampaign.data.buildOrder.children.Keys)) {
    if(-not @($limitedCampaign.data.Values | Where-Object {$_.tag -eq 'scene' -and $_.attributes.id -eq $limitedCampaign.data.buildOrder.children[$entryKey].attributes.id}).Count) {$limitedCampaign.data.buildOrder.children.Remove($entryKey)}
}
Save-LimitedJson $limitedCampaignPath $limitedCampaign
$limitedProjectPath=Join-Path $limitedContent 'game.project.json'
$limitedProject=Read-LimitedJson $limitedProjectPath
foreach($entryKey in @($limitedProject.data.scenes.children.Keys)) {
    $scenePath=$limitedProject.data.scenes.children[$entryKey].attributes.path
    if($scenePath -notmatch '^Assets/Game/Levels/([^/]+)/' -or -not $limitedFolders.Contains($Matches[1])) {$limitedProject.data.scenes.children.Remove($entryKey)}
}
Save-LimitedJson $limitedProjectPath $limitedProject
foreach($entryKey in @($limitedCatalog.data.Keys)) {
    $assetPath=$limitedCatalog.data[$entryKey].attributes.path
    if(($assetPath -match '^Levels/([^/]+)/' -and -not $limitedFolders.Contains($Matches[1])) -or $assetPath -like 'Scenes/*') {$limitedCatalog.data.Remove($entryKey)}
}
Save-LimitedJson $limitedCatalogPath $limitedCatalog
foreach($directory in Get-ChildItem -LiteralPath (Join-Path $limitedRoot 'Levels') -Directory) {
    if($limitedFolders.Contains($directory.Name)) {continue}
    $target=[IO.Path]::GetFullPath($directory.FullName)
    if(-not $target.StartsWith($limitedBuildRoot,[StringComparison]::OrdinalIgnoreCase)) {throw 'Level deletion escaped the published build directory.'}
    Remove-Item -LiteralPath $target -Recurse -Force
}
$limitedScenes=[IO.Path]::GetFullPath((Join-Path $limitedRoot 'Scenes'))
if((Test-Path -LiteralPath $limitedScenes) -and $limitedScenes.StartsWith($limitedBuildRoot,[StringComparison]::OrdinalIgnoreCase)) {Remove-Item -LiteralPath $limitedScenes -Recurse -Force}
Save-LimitedJson (Join-Path $limitedContent 'BUILD-CONTENTS.json') ([ordered]@{platform=$RuntimeIdentifier;levelCount=$LevelCount;levels=$limitedLevels;supportScenes=@('BootStrap','MainMenu')})
Write-Host "Limited campaign to $LevelCount levels: $($limitedLevels.name -join ', ')"
