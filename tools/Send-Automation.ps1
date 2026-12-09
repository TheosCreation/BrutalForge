<#
.SYNOPSIS
Sends automation commands to a BrutalForge player or editor started with --automation (see AUTOMATION.md).

.DESCRIPTION
Each command is one JSON object. Pass them as arguments, or pass -Script with a file of one command per line (blank lines
and lines starting with // or # are skipped). Commands run in order; the script prints each reply as one JSON line and
stops at the first failure unless -ContinueOnError.

.EXAMPLE
tools/Send-Automation.ps1 '{"cmd":"state"}'
tools/Send-Automation.ps1 -Port 47101 '{"cmd":"click","x":420,"y":96}' '{"cmd":"screenshot","path":".build/clips/shot.png"}'
tools/Send-Automation.ps1 -Script Games/YoureHereAgain/Clips/grapple-run.jsonl
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$Command,
    [string]$Script,
    [int]$Port = 47100,
    [int]$ConnectSeconds = 30,
    [switch]$ContinueOnError
)
$ErrorActionPreference = 'Stop'
$lines = [System.Collections.Generic.List[string]]::new()
if ($Script) {
    foreach ($line in Get-Content -LiteralPath $Script -Encoding UTF8) {
        $trimmed = $line.Trim()
        if ($trimmed -and -not $trimmed.StartsWith('//') -and -not $trimmed.StartsWith('#')) { $lines.Add($trimmed) }
    }
}
if ($Command) { foreach ($item in $Command) { $lines.Add($item) } }
if ($lines.Count -eq 0) { $lines.Add('{"cmd":"help"}') }

# The player may still be starting: retry the connection for a while.
$client = $null
$deadline = [DateTime]::UtcNow.AddSeconds($ConnectSeconds)
while (-not $client) {
    try { $client = [System.Net.Sockets.TcpClient]::new('127.0.0.1', $Port) }
    catch {
        if ([DateTime]::UtcNow -gt $deadline) { throw "Nothing is listening on port $Port. Start the player or editor with --automation $Port." }
        Start-Sleep -Milliseconds 250
    }
}
$client.NoDelay = $true
$stream = $client.GetStream()
$utf8 = [System.Text.UTF8Encoding]::new($false)
$writer = [System.IO.StreamWriter]::new($stream, $utf8)
$writer.NewLine = "`n"
$writer.AutoFlush = $true
$reader = [System.IO.StreamReader]::new($stream, $utf8)
$failed = $false
try {
    $id = 0
    $outstanding = [System.Collections.Generic.HashSet[int]]::new()
    function Read-Reply {
        $reply = $reader.ReadLine()
        if ($null -eq $reply) { throw 'The connection closed before a reply.' }
        Write-Output $reply
        $parsed = $reply | ConvertFrom-Json
        [void]$outstanding.Remove([int]$parsed.id)
        if (-not $parsed.ok) { $script:failed = $true }
    }
    foreach ($line in $lines) {
        $id++
        $request = $line | ConvertFrom-Json
        $request | Add-Member -NotePropertyName id -NotePropertyValue $id -Force
        [void]$outstanding.Add($id)
        $writer.WriteLine(($request | ConvertTo-Json -Compress -Depth 30))
        # An async command runs alongside the next ones; its reply is collected whenever it arrives.
        if ($request.async -ne $true) {
            while ($outstanding.Contains($id)) { Read-Reply }
        }
        if ($failed -and -not $ContinueOnError) { break }
    }
    while ($outstanding.Count -gt 0 -and -not ($failed -and -not $ContinueOnError)) { Read-Reply }
}
finally {
    $client.Dispose()
}
if ($failed) { exit 1 }
