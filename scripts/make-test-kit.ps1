# Makes logs\test-kit for trying the app on another PC: Setup.exe, the speech model, and a text that says what to do.
# Copy the whole folder to a USB stick. It installs nothing and uploads nothing.
#
#   powershell -ExecutionPolicy Bypass -File scripts\make-test-kit.ps1
#   powershell -ExecutionPolicy Bypass -File scripts\make-test-kit.ps1 -NoSetup     with the Setup.exe that is in logs\setup
param(
    [string]$Version,
    [switch]$NoSetup,
    [string]$Out
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Out) { $Out = Join-Path $root 'logs\test-kit' }

if (-not $NoSetup) {
    if ($Version) { & (Join-Path $PSScriptRoot 'make-setup.ps1') -Version $Version } else { & (Join-Path $PSScriptRoot 'make-setup.ps1') }
}
$setup = Get-ChildItem (Join-Path $root 'logs\setup\releases') -Filter '*-win-Setup.exe' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $setup) { throw 'There is no Setup.exe in logs\setup\releases. Leave out -NoSetup.' }

# Only what this script itself puts there is replaced.
New-Item -ItemType Directory -Force -Path $Out | Out-Null
Copy-Item $setup.FullName (Join-Path $Out 'Setup.exe') -Force

# The speech model, as the app looks for it: the same names, sizes and SHA-256 as in FeatureList.cs.
$list = [IO.File]::ReadAllText((Join-Path $root 'src\Assistant.Engine\Features\FeatureList.cs'))
$talking = [regex]::Match($list, '(?s)FeatureVersion Talking .*?\]\);').Value
$files = [regex]::Matches($talking, 'new\("([^"]+)", (\d+), "([0-9a-f]{64})"\)')
if ($files.Count -eq 0) { throw 'FeatureList.cs has no files for the speech model.' }
foreach ($file in $files) {
    $relative = $file.Groups[1].Value -replace '/', '\'
    $from = Join-Path $root "models\$relative"
    if (-not (Test-Path $from)) { throw "models\$relative is not there. Get it with scripts\get-models.ps1." }
    $to = Join-Path $Out "models\$relative"
    if (-not (Test-Path $to) -or (Get-FileHash $to -Algorithm SHA256).Hash -ne $file.Groups[3].Value) {
        New-Item -ItemType Directory -Force -Path (Split-Path $to) | Out-Null
        Copy-Item $from $to -Force
        if ((Get-FileHash $to -Algorithm SHA256).Hash -ne $file.Groups[3].Value) { throw "models\$relative is another file than FeatureList.cs says." }
    }
}

# At most 12 short lines.
$text = @'
VOICE CONTROL (TEST)

1. Use a PC of your own. On a PC of the company, ask IT first: it may block this, and then IT decides.
2. Open Setup.exe. It installs for you only, and starts the app.
3. "Windows protected your PC": click "More info", then "Run anyway". It is not signed yet.
4. If your virus scanner or the company blocks it, stop there. Don't try to get round it.
5. Set-up opens. At "Not everything is here yet", click "Get from a folder" and choose this folder.
6. Wait for "Talking and typing: ready", and go on. The practice in set-up does nothing in other windows.
7. After set-up it really clicks and types. Say "stop" to stop it. Quit it from its icon near the clock.
8. To remove it: Windows Settings, Apps, "Voice control (test)", Uninstall.
'@
[IO.File]::WriteAllText((Join-Path $Out 'Read me first.txt'), ($text -replace "`r?`n", "`r`n"), (New-Object Text.UTF8Encoding $true))

$size = (Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum
"The test kit is in {0}: {1:0} MB" -f $Out, ($size / 1MB)
