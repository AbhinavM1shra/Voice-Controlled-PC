# Records your voice for the speech-to-text side-by-side test (Parakeet vs Whisper).
# Shows one phrase at a time; press Enter, then say it within the 3 seconds shown.
# Saves 16 kHz mono WAVs and expected.tsv into logs\stt-test (logs\ is never committed).
#   powershell -ExecutionPolicy Bypass -File scripts\record-stt-test.ps1
param([double]$Seconds = 3)
$ErrorActionPreference = 'Stop'
Add-Type -Namespace Mci -Name Win -MemberDefinition '[DllImport("winmm.dll", CharSet = CharSet.Unicode)] public static extern int mciSendString(string command, System.Text.StringBuilder ret, int retLength, System.IntPtr callback);'
function Send([string]$cmd) {
    $err = [Mci.Win]::mciSendString($cmd, $null, 0, [IntPtr]::Zero)
    if ($err -ne 0) { throw "MCI error $err on: $cmd" }
}

$phrases = @(
    'open Claude', 'open Chrome', 'open Notepad', 'switch to Word', 'close this window',
    'click on close', 'click on all bookmarks', 'yes', 'no', 'command mode',
    'dictation mode', 'undo', 'go back', 'press enter', 'press escape',
    'scroll down', 'select all', 'make that bold', 'open Claude', 'yes',
    'please close this window', 'click on AI mode',
    'Dear Sam, thanks for the update on the quarterly review.',
    'Let us meet on Monday at ten thirty.'
)
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'logs\stt-test'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$tsv = @()
Write-Host "Recording $($phrases.Count) phrases, $Seconds s each, into $out"
Write-Host 'Speak normally, as you do with the voice app.'
for ($i = 0; $i -lt $phrases.Count; $i++) {
    $n = '{0:D2}' -f ($i + 1)
    $file = Join-Path $out "$n.wav"
    Write-Host ''
    Write-Host "[$n/$($phrases.Count)]  Say:  $($phrases[$i])" -ForegroundColor Cyan
    Read-Host '  Press Enter, then speak' | Out-Null
    Send 'open new type waveaudio alias rec'
    try {
        Send 'set rec bitspersample 16 channels 1 samplespersec 16000 bytespersec 32000 alignment 2'
        Send 'record rec'
        Write-Host '  recording...' -ForegroundColor Yellow
        Start-Sleep -Milliseconds ([int]($Seconds * 1000))
        Send 'stop rec'
        Send "save rec `"$file`""
    } finally {
        Send 'close rec'
    }
    $tsv += "$n.wav`t$($phrases[$i])"
}
Set-Content -Path (Join-Path $out 'expected.tsv') -Value $tsv -Encoding UTF8
Write-Host ''
Write-Host "Done: $($phrases.Count) recordings in $out" -ForegroundColor Green
