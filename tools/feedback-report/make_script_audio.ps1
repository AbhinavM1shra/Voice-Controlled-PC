# Feedback round 3, step 4 (17 Dec 2026): the tester script as speech, one 16 kHz mono WAV per line.
# Reads the "say" column of demo\feedback-script-v2.tsv and speaks it with a Windows voice (Windows.Media.
# SpeechSynthesis, on this PC; nothing is sent anywhere). Writes recordings\script-v2\<voice>\A1.wav ...
# (recordings\ is never committed).
#   powershell -ExecutionPolicy Bypass -File tools\feedback-report\make_script_audio.ps1
#   powershell -ExecutionPolicy Bypass -File tools\feedback-report\make_script_audio.ps1 -Voice Ravi
param(
    [string]$Voice = 'Heera',          # part of the voice's name; an Indian English one: Heera or Ravi
    [string]$Script = '',
    [string]$Out = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $Script) { $Script = Join-Path $root 'demo\feedback-script-v2.tsv' }

Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Media.SpeechSynthesis.SpeechSynthesizer, Windows.Media.SpeechSynthesis, ContentType = WindowsRuntime]
$null = [Windows.Storage.Streams.DataReader, Windows.Storage.Streams, ContentType = WindowsRuntime]
$asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() |
    Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } |
    Select-Object -First 1
function Wait-Async($operation, [Type]$type) {
    $task = $asTask.MakeGenericMethod($type).Invoke($null, @($operation))
    $task.Wait()
    $task.Result
}

$voices = [Windows.Media.SpeechSynthesis.SpeechSynthesizer]::AllVoices
$chosen = $voices | Where-Object { $_.DisplayName -like "*$Voice*" } | Select-Object -First 1
if (-not $chosen) { $chosen = $voices | Where-Object { $_.Language -eq 'en-IN' } | Select-Object -First 1 }
if (-not $chosen) { $chosen = $voices | Where-Object { $_.Language -like 'en-*' } | Select-Object -First 1 }
if (-not $chosen) { throw 'No English voice is installed (Settings > Time & language > Speech > Manage voices).' }
if ($chosen.DisplayName -notlike "*$Voice*") { Write-Host "Voice $Voice is not installed: using $($chosen.DisplayName)." }
if (-not $Out) { $Out = Join-Path $root ('recordings\script-v2\' + ($chosen.DisplayName -replace '^Microsoft ', '' -replace '[^A-Za-z0-9]', '').ToLowerInvariant()) }
New-Item -ItemType Directory -Force -Path $Out | Out-Null

$synthesizer = New-Object Windows.Media.SpeechSynthesis.SpeechSynthesizer
$synthesizer.Voice = $chosen
$rows = Import-Csv -Path $Script -Delimiter "`t" -Encoding UTF8
foreach ($row in $rows) {
    $stream = Wait-Async ($synthesizer.SynthesizeTextToStreamAsync($row.say)) ([Windows.Media.SpeechSynthesis.SpeechSynthesisStream])
    $reader = New-Object Windows.Storage.Streams.DataReader ($stream.GetInputStreamAt(0))
    $null = Wait-Async ($reader.LoadAsync([uint32]$stream.Size)) ([uint32])
    $bytes = New-Object byte[] ([int]$stream.Size)
    $reader.ReadBytes($bytes)
    [System.IO.File]::WriteAllBytes((Join-Path $Out "$($row.id).wav"), $bytes)
}
Write-Host "$($rows.Count) lines spoken by $($chosen.DisplayName) ($($chosen.Language)) -> $Out"
