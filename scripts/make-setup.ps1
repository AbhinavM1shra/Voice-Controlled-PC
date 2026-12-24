# Builds Setup.exe and an update package of the app into logs\setup. It installs nothing and uploads nothing.
#
#   powershell -ExecutionPolicy Bypass -File scripts\make-setup.ps1
#   powershell -ExecutionPolicy Bypass -File scripts\make-setup.ps1 -Version 0.1.1
#   powershell -ExecutionPolicy Bypass -File scripts\make-setup.ps1 -Version 0.2.0-beta.1 -Channel beta
#
# Setup.exe installs for this user only, without an administrator, with a shortcut in the Start menu and none on the desktop.
# The app's ID and name are in src\Assistant.App\AppInfo.cs, its version in src\Assistant.App\Assistant.App.csproj.
# Works in Windows PowerShell 5.1 and PowerShell 7.
param(
    # Like 0.1.0 or 0.2.0-beta.1. Without it: the one in Assistant.App.csproj.
    [string]$Version,
    # "beta" is for people who have turned on "Try new versions early".
    [ValidateSet('win', 'beta')][string]$Channel = 'win',
    # SIGNING, not used yet: the command that signs one file, with {{file}} in place of its name. Velopack runs it for the app's files, Update.exe
    # and Setup.exe while it packs them, because Setup.exe can't be signed well afterwards. Never write a password here: take it from the environment.
    [string]$SignTemplate = $env:VOICE_SIGN_TEMPLATE,
    [string]$Out
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$app = Join-Path $root 'src\Assistant.App'
if (-not $Out) { $Out = Join-Path $root 'logs\setup' }
$watch = [Diagnostics.Stopwatch]::StartNew()

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) {
    $dotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (-not (Test-Path $dotnet)) { throw 'No dotnet on PATH or in %USERPROFILE%\.dotnet. Install the .NET 10 SDK.' }
    $env:DOTNET_ROOT = Split-Path $dotnet
}

function Read-One([string]$File, [string]$Pattern) {
    $found = [regex]::Matches([IO.File]::ReadAllText($File), $Pattern)
    if ($found.Count -ne 1) { throw "$File has $($found.Count) places like '$Pattern', and should have one." }
    $found[0].Groups[1].Value
}
function Invoke-Tool([string]$What) {
    # Windows PowerShell 5.1 makes an error of each line a program writes to its error output.
    $before = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    & $dotnet @args | Out-Host
    $ErrorActionPreference = $before
    if ($LASTEXITCODE -ne 0) { throw "$What did not work (exit code $LASTEXITCODE)." }
}

$id = Read-One (Join-Path $app 'AppInfo.cs') 'const string Id = "([A-Za-z0-9]+)"'
$name = Read-One (Join-Path $app 'AppInfo.cs') 'const string InstalledName = "([^"]+)"'
if (-not $Version) { $Version = Read-One (Join-Path $app 'Assistant.App.csproj') '<Version>([^<]+)</Version>' }
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$') { throw "'$Version' is not a version like 0.1.0." }

# ---- 1. The app, with .NET ------------------------------------------------------------------------------
# In folders of its own, so that a copy that runs from the repository doesn't mind.
$files = Join-Path $Out 'app'
if (Test-Path $files) {
    # Only what this script has made: with -Out somebody can name any folder.
    if ((Get-ChildItem $files -Force | Select-Object -First 1) -and -not (Test-Path (Join-Path $files 'installed.txt'))) { throw "$files is not from this script. Choose another folder with -Out." }
    Remove-Item -Recurse -Force $files
}
Invoke-Tool 'dotnet publish' publish $app -c Release -r win-x64 --self-contained -o $files --artifacts-path (Join-Path $Out 'build') "-p:Version=$Version" -v quiet --nologo
if (-not (Test-Path (Join-Path $files 'installed.txt'))) { throw 'installed.txt is not there. Without it the app takes itself for a copy from the repository.' }

# ---- 2. The camera's small models: 12 MB. The others are not part of it ---------------------------------
$list = [IO.File]::ReadAllText((Join-Path $root 'src\Assistant.Engine\Features\FeatureList.cs'))
$models = [regex]::Matches($list, 'new\("(vision/[^"]+)", (\d+), "([0-9a-f]{64})"\)')
if ($models.Count -eq 0) { throw 'FeatureList.cs has no models for the camera.' }
foreach ($model in $models) {
    $relative = $model.Groups[1].Value -replace '/', '\'
    $from = Join-Path $root "models\$relative"
    if (-not (Test-Path $from)) { throw "models\$relative is not there. Get it with scripts\get-vision-models.ps1." }
    if ((Get-FileHash $from -Algorithm SHA256).Hash -ne $model.Groups[3].Value) { throw "models\$relative is another file than FeatureList.cs says." }
    $to = Join-Path $files "models\$relative"
    New-Item -ItemType Directory -Force -Path (Split-Path $to) | Out-Null
    Copy-Item $from $to
}

# ---- 3. Microsoft's C++ runtime, which OpenVINO needs --------------------------------------------------
# Its installer would ask for an administrator. Next to the program these files work without one.
foreach ($file in 'msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll') {
    $from = Join-Path $env:WINDIR "System32\$file"
    $signature = Get-AuthenticodeSignature $from
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw "$from is not signed by Microsoft." }
    Copy-Item $from (Join-Path $files $file)
}

# ---- 4. Setup.exe and the update package ----------------------------------------------------------------
$releases = Join-Path $Out 'releases'
New-Item -ItemType Directory -Force -Path $releases | Out-Null
$pack = @('vpk', '--skip-updates', '--yes', 'pack', '--packId', $id, '--packVersion', $Version, '--packTitle', $name, '--packDir', $files, '--mainExe', 'Assistant.App.exe',
    '--outputDir', $releases, '--channel', $Channel, '--runtime', 'win-x64', '--shortcuts', 'StartMenuRoot', '--noPortable')
$news = Join-Path $app 'WhatsNew.md'
if (Test-Path $news) { $pack += '--releaseNotes', $news }
if ($SignTemplate) { $pack += '--signTemplate', $SignTemplate }
Push-Location $root # the tool is in .config\dotnet-tools.json
try {
    Invoke-Tool 'dotnet tool restore' tool restore -v quiet
    Invoke-Tool 'vpk pack' @pack
} finally { Pop-Location }

$setup = Get-ChildItem $releases -Filter "*$Channel-Setup.exe" | Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $setup) { throw "vpk made no Setup.exe in $releases." }
$folder = (Get-ChildItem $files -Recurse -File | Measure-Object Length -Sum).Sum
''
"{0} {1}, channel {2}{3}" -f $name, $Version, $Channel, $(if ($SignTemplate) { '' } else { ', NOT SIGNED' })
"  {0}: {1:0} MB (installed: {2:0} MB)" -f $setup.FullName, ($setup.Length / 1MB), ($folder / 1MB)
"  made in {0:0} s. Nothing was installed." -f $watch.Elapsed.TotalSeconds
