# Starts the app (src/Assistant.App): voice control with its window. Same as `dotnet run --project src/Assistant.App`,
# but also finds a .NET SDK installed per user in %USERPROFILE%\.dotnet that is not on PATH.
# Everything after the script name goes to the app (src/Assistant.App/README.md lists the options):
#   powershell -ExecutionPolicy Bypass -File scripts\app.ps1
#   powershell -ExecutionPolicy Bypass -File scripts\app.ps1 --no-act
#   powershell -ExecutionPolicy Bypass -File scripts\app.ps1 --pretend
$ErrorActionPreference = 'Stop'
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) {
    $dotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (-not (Test-Path $dotnet)) { throw 'No dotnet on PATH or in %USERPROFILE%\.dotnet. Install the .NET 10 SDK.' }
    # The app's own exe looks for the runtime here when it is not under Program Files.
    $env:DOTNET_ROOT = Split-Path $dotnet
}
$root = Split-Path -Parent $PSScriptRoot
& $dotnet run --project (Join-Path $root 'src\Assistant.App') -- @args
exit $LASTEXITCODE
