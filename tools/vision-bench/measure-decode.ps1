<#
Vision lane, Step 9: does the camera slow Parakeet down?

The 23 lines of the voice demo (demo/voice-demo.md as it was before commit 87cb030 removed it) are
spoken by Windows' own text-to-speech (offline) into one WAV, 1.5 s apart, after 10 s of silence
so the camera and its models are up before the first word. Assistant.Voice replays it with the
camera off (no --gesture) and on (--gesture, or -Mode all for --gesture=all), -Runs times each,
taking turns. Each run's voice log gives Parakeet's decode time per utterance (timings_ms.decode);
the script prints the medians and the per-utterance difference. Nothing is clicked or typed
(--no-act). The WAV, the logs and the vision logs go to demo/output/vision-bench (not committed).

  powershell -ExecutionPolicy Bypass -File tools/vision-bench/measure-decode.ps1 [-Runs 2] [-Mode face|all]
#>
param(
    [int]$Runs = 2,
    [ValidateSet("face", "all")] [string]$Mode = "face"
)
$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$out = Join-Path $root "demo\output\vision-bench"
New-Item -ItemType Directory -Force $out | Out-Null
$exe = Join-Path $root "src\Assistant.Voice\bin\Debug\net10.0-windows10.0.22621.0\Assistant.Voice.exe"
if (-not (Test-Path $exe)) { throw "Build first: dotnet build src/Assistant.Voice" }
if (-not $env:DOTNET_ROOT) { $env:DOTNET_ROOT = Join-Path $env:USERPROFILE ".dotnet" }

# The demo's lines, in order ("close window" and "no" are two).
$lines = @("open notepad", "um, so the meeting is, uh, moved to Thursday", "new line", "next item", "um, select all please",
    "umm, click send", "close window", "no", "open word", "toggle bold", "this part is bold", "toggle bold",
    "thanks for the update", "switch to notepad", "command mode", "thanks for the update", "type that", "default mode",
    "literal select all", "make that a command", "make that a command", "this line goes away", "scratch that")

$wav = Join-Path $out "voice-demo-tts.wav"
if (-not (Test-Path $wav)) {
    Add-Type -AssemblyName System.Speech
    $synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
    $format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
    $synth.SetOutputToWaveFile($wav, $format)
    $prompt = New-Object System.Speech.Synthesis.PromptBuilder
    $prompt.AppendBreak([TimeSpan]::FromSeconds(10))
    foreach ($line in $lines) {
        $prompt.AppendText($line)
        $prompt.AppendBreak([TimeSpan]::FromMilliseconds(1500))
    }
    $synth.Speak($prompt)
    $synth.SetOutputToNull()
    $synth.Dispose()
    Write-Host "Spoken by $($synth.Voice.Name): $wav"
}

function Read-Decodes([string]$log) {
    $decodes = @{}
    foreach ($l in Get-Content $log) {
        if (-not $l.Trim()) { continue }
        $o = $l | ConvertFrom-Json
        if ($o.utterance_id -and $o.timings_ms -and $o.timings_ms.decode) { $decodes[[int]$o.utterance_id] = [double]$o.timings_ms.decode }
    }
    return $decodes
}

function Get-Median([double[]]$values) {
    if ($values.Count -eq 0) { return [double]::NaN }
    $sorted = $values | Sort-Object
    $n = $sorted.Count
    if ($n % 2 -eq 1) { return $sorted[[int][math]::Floor($n / 2)] }
    return ($sorted[$n / 2 - 1] + $sorted[$n / 2]) / 2
}

$results = @{ off = @(); on = @() }
for ($run = 1; $run -le $Runs; $run++) {
    foreach ($camera in @("off", "on")) {
        $log = Join-Path $out "decode-$camera-$run.jsonl"
        if (Test-Path $log) { Remove-Item $log }
        $appArgs = @("--wav", $wav, "--no-act", "--no-bar", "--no-slm-start", "--log", $log)
        if ($camera -eq "on") { $appArgs += $(if ($Mode -eq "all") { "--gesture=all" } else { "--gesture" }) }
        Write-Host "Run $run, camera $camera ..."
        & $exe @appArgs | Out-Null
        $d = Read-Decodes $log
        Write-Host ("  {0} utterances, median decode {1:0} ms" -f $d.Count, (Get-Median @($d.Values)))
        $results[$camera] += , $d
    }
}

$off = @($results.off | ForEach-Object { $_.Values })
$on = @($results.on | ForEach-Object { $_.Values })
# Per utterance: the camera-on decode minus the camera-off decode of the same run.
$diffs = @()
for ($i = 0; $i -lt $Runs; $i++) {
    foreach ($id in $results.off[$i].Keys) {
        if ($results.on[$i].ContainsKey($id)) { $diffs += $results.on[$i][$id] - $results.off[$i][$id] }
    }
}
Write-Host ""
Write-Host ("Parakeet decode, camera off: median {0:0} ms over {1} utterances" -f (Get-Median $off), $off.Count)
Write-Host ("Parakeet decode, camera on ({0}): median {1:0} ms over {2} utterances" -f $Mode, (Get-Median $on), $on.Count)
Write-Host ("Per utterance, on minus off: median {0:0} ms, mean {1:0} ms (target: at most 20 ms)" -f (Get-Median $diffs), (($diffs | Measure-Object -Average).Average))
