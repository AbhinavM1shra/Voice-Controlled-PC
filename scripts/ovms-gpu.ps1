<#
.SYNOPSIS
    Block 6b: OpenVINO Model Server with Phi-4-mini on the Arc GPU, at http://127.0.0.1:8000/v1.

.DESCRIPTION
    Serves the fine-tuned menu model (tools/slm-dataset, run 1: microsoft/Phi-4-mini-instruct with
    the 6b adapter merged, int4 symmetric, group 128) from
    %USERPROFILE%\ovms-models\phi4mini-menu-int4-sym-g128 as "phi4mini-menu", with prefix caching
    and a compiled-model cache. When that folder is missing, or with -Base, it serves the model
    used before fine-tuning: OpenVINO/Phi-4-mini-instruct-int4-ov (AWQ int4, asymmetric, group 64)
    with the graph.pbtxt in its own folder.

    The voice console starts this script itself when nothing answers at slm.openvino_endpoint
    (2026-12-10: it served the base model then, so a test of the fine-tuned model ran on the base
    model without anyone noticing). Runs in the foreground: Ctrl+C stops it.

.EXAMPLE
    .\scripts\ovms-gpu.ps1
.EXAMPLE
    .\scripts\ovms-gpu.ps1 -Base
#>
param(
    [string]$Ovms = "$env:USERPROFILE\ovms\ovms.exe",
    [string]$ModelPath = "$env:USERPROFILE\ovms-models\phi4mini-menu-int4-sym-g128",
    [string]$ModelName = 'phi4mini-menu',
    [switch]$Base,
    [string]$BasePath = "$env:USERPROFILE\ovms-models\OpenVINO\Phi-4-mini-instruct-int4-ov",
    [string]$BaseName = 'OpenVINO/Phi-4-mini-instruct-int4-ov',
    [string]$CacheDir = "$env:USERPROFILE\ovms-models\.ov_cache",
    [int]$Port = 8000
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Ovms)) { throw "No OVMS at $Ovms (pass -Ovms)." }
$setup = Join-Path (Split-Path $Ovms) 'setupvars.ps1'
if (Test-Path $setup) { . $setup | Out-Null }

if (-not $Base -and -not (Test-Path "$ModelPath\openvino_model.xml")) {
    Write-Host "No fine-tuned model in $ModelPath, so serving the base model instead."
    $Base = $true
}

if ($Base) {
    if (-not (Test-Path "$BasePath\graph.pbtxt")) { throw "No graph.pbtxt in $BasePath (pass -BasePath)." }
    Write-Host "Block 6b: $BaseName (base, not fine-tuned) on GPU at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
    & $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --model_path $BasePath --model_name $BaseName
}
else {
    New-Item -ItemType Directory -Force $CacheDir | Out-Null
    Write-Host "Block 6b: $ModelName (fine-tuned) on GPU at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
    & $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --model_path $ModelPath --model_name $ModelName `
        --task text_generation --target_device GPU --enable_prefix_caching true --cache_dir $CacheDir
}
