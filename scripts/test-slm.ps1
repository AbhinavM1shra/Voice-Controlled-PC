<#
.SYNOPSIS
    Test the SLM: type a request and see how the planner model (Qwen3-4B) breaks it into steps.

.DESCRIPTION
    For each request this shows:
      - the model's answer as it came: the JSON tool calls (one per step), or its text;
      - the steps the code reads from them, after the same checks the voice app makes;
      - the verdict: OK (a plan the app would run), REJECTED (and why), NOT A COMMAND, ASKS, or NO ANSWER;
      - step 1 as Block 10 would be sent it.
    The request goes straight to the planner, skipping the command grammar, with the same prompt,
    tools, time limit and checks as the voice app (Assistant.Understand's SlmEscalation.CheckPlanAsync).
    Nothing is run on the PC. The screen the model is told about is a fake one: Chrome on a new
    tab by default, or Word or Outlook (-App).

    When nothing answers at the endpoint, this starts scripts\ovms-gpu.ps1 (OpenVINO Model Server,
    Qwen3-4B on the GPU) in its own minimised window and waits until the model is served. The
    first answer after a start is slow (the model is compiled for the GPU); later ones take 1-3 s.
    The server keeps running after this script ends: close its window to stop it.

.EXAMPLE
    .\scripts\test-slm.ps1
    Type requests one at a time; :quit ends with a summary.
.EXAMPLE
    .\scripts\test-slm.ps1 "Open a new tab and open YouTube in it."
.EXAMPLE
    .\scripts\test-slm.ps1 -File scripts\slm-test-sentences.txt
.EXAMPLE
    .\scripts\test-slm.ps1 "Switch to Word and make the text bold" -App Word -ShowPrompt
.EXAMPLE
    .\scripts\test-slm.ps1 -File scripts\slm-test-sentences.txt -Repeat 10
    Measure: every request 10 times, in rounds, each answer scored against the plan after "=>" on its line
    (the format is in scripts\slm-test-sentences.txt). Ends with how often each request was right.
.EXAMPLE
    .\scripts\test-slm.ps1 "Open YouTube in a new tab => keys ctrl+t; go youtube" -Repeat 5
.EXAMPLE
    .\scripts\test-slm.ps1 -File scripts\slm-test-sentences.txt -Repeat 10 -Model Qwen3
    The same with Qwen3-4B in int4 (-Model Qwen3Int8: int8). With no -Model, int8 is used when it is downloaded
    (as scripts\ovms-gpu.ps1 does), else int4, and a server already running either one is used as it is.
    With -Model, a server running the other one is not used.
#>
param(
    [Parameter(Position = 0, ValueFromRemainingArguments = $true)][string[]]$Sentence,
    [string]$File,
    [ValidateSet('Chrome', 'Word', 'Outlook')][string]$App = 'Chrome',
    [switch]$ShowPrompt,
    [ValidateRange(1, 100)][int]$Repeat = 1,
    [ValidateSet('Qwen3', 'Qwen3Int8')][string]$Model,
    [string]$Endpoint = 'http://127.0.0.1:8000/v1',
    [int]$WaitSeconds = 300
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
# Requests and answers can hold non-ASCII text (rupee signs, names): pass them to and from dotnet as UTF-8.
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

function Get-ServedModels {
    try { @((Invoke-RestMethod -Uri "$Endpoint/models" -TimeoutSec 3).data | ForEach-Object { $_.id }) } catch { $null }
}

# 1. The model server, with Qwen3-4B: -Model Qwen3 is int4, -Model Qwen3Int8 int8. With neither, int8 when it is
# downloaded (17 Dec 2026: 82% of plans right against 42% for int4), as scripts\ovms-gpu.ps1 chooses.
$repositories = @((Join-Path $root 'models'), (Join-Path $env:USERPROFILE 'ovms-models'))
$chosen = $PSBoundParameters.ContainsKey('Model')
if (-not $chosen) {
    $Model = if ($repositories | Where-Object { Test-Path (Join-Path $_ 'OpenVINO\Qwen3-4B-int8-ov\graph.pbtxt') }) { 'Qwen3Int8' } else { 'Qwen3' }
}
$folder = if ($Model -eq 'Qwen3Int8') { 'Qwen3-4B-int8-ov' } else { 'Qwen3-4B-int4-ov' }
$served = Get-ServedModels
if (-not $chosen -and ($served | Where-Object { $_ -match 'qwen3-4b' })) {
    # No model asked for: the Qwen3-4B already served is used, whichever it is.
    $folder = ($served | Where-Object { $_ -match 'qwen3-4b' } | Select-Object -First 1) -replace '^.*/', ''
}
if ($served -and -not ($served | Where-Object { $_ -like "*$folder*" })) {
    throw "The server at $Endpoint serves $($served -join ', '), not $folder. Close that server's window (or Ctrl+C in it) and run this again: this starts the right one."
}
if ($null -eq $served) {
    $repository = $null
    foreach ($candidate in $repositories) {
        if (Test-Path (Join-Path $candidate "OpenVINO\$folder\graph.pbtxt")) { $repository = $candidate; break }
    }
    if (-not $repository) {
        throw "Nothing answers at $Endpoint, and $folder is not in $(Join-Path $root 'models') or $(Join-Path $env:USERPROFILE 'ovms-models'). See scripts\ovms-gpu.ps1 for the download."
    }
    Write-Host "Starting the model server ($folder from $repository) in its own window..."
    $server = Join-Path $PSScriptRoot 'ovms-gpu.ps1'
    Start-Process powershell.exe -WindowStyle Minimized -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-NoExit', '-File', "`"$server`"", '-Repository', "`"$repository`"", '-Model', $Model)
    $deadline = (Get-Date).AddSeconds($WaitSeconds)
    while ($null -eq ($served = Get-ServedModels)) {
        if ((Get-Date) -gt $deadline) { throw "The model server did not answer within $WaitSeconds s: look at its window." }
        Write-Host -NoNewline '.'
        Start-Sleep -Seconds 3
    }
    Write-Host ''
}
if (-not ($served | Where-Object { $_ -match 'qwen3' })) {
    Write-Warning "The server at $Endpoint serves $($served -join ', '), not Qwen3-4B: every request will say NOT ASKED. Stop that server and run this again."
}
else {
    Write-Host "Model server: $($served -join ', ')"
}

# 2. The harness, every line straight to the planner.
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe' }
if (-not (Test-Path $dotnet)) { throw 'No dotnet: install the .NET 10 SDK.' }
$harnessArgs = @('run', '--project', (Join-Path $root 'src\Assistant.Harness'), '--', '--plan', '--app', $App.ToLowerInvariant())
if ($ShowPrompt) { $harnessArgs += '--prompt' }
if ($Repeat -gt 1) { $harnessArgs += @('--repeat', "$Repeat") }

$requests = @()
if ($File) { $requests += Get-Content -Encoding UTF8 $File | Where-Object { $_.Trim() -and -not $_.TrimStart().StartsWith('#') } }
if ($Sentence) { $requests += ($Sentence -join ' ') }
if ($requests.Count -gt 0) {
    ($requests + ':quit') | & $dotnet @harnessArgs
}
else {
    & $dotnet @harnessArgs
}
