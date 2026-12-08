<#
.SYNOPSIS
    Block 6b on the NPU: OpenVINO Model Server with Phi-4-mini exported for NPU, at
    http://127.0.0.1:8000/v1.

.DESCRIPTION
    The model is microsoft/Phi-4-mini-instruct exported with
        optimum-cli export openvino --weight-format int4 --sym --ratio 1.0 --group-size 128
    (symmetric INT4, as the NPU needs). The NPU compiles for a fixed prompt length:
    -MaxPromptLen must be above the longest 6b prompt (the system prompt plus the menu of the
    busiest screen, see Assistant.SlmProbe). The compiled model is kept in -CacheDir, so only the
    first start pays for compiling. -Device GPU serves the same model on the GPU, so the two can
    be compared with only the device changed. Runs in the foreground: Ctrl+C stops it.
    scripts\ovms-gpu.ps1 still serves the GPU model used so far.

.EXAMPLE
    .\scripts\ovms-npu.ps1
.EXAMPLE
    .\scripts\ovms-npu.ps1 -Device GPU
#>
param(
    [string]$Ovms = "$env:USERPROFILE\ovms\ovms.exe",
    [string]$ModelPath = "$env:USERPROFILE\ovms-models\npu\Phi-4-mini-instruct-int4-sym-g128",
    [string]$ModelName = 'Phi-4-mini-instruct-int4-sym-g128',
    [ValidateSet('NPU', 'GPU', 'CPU')][string]$Device = 'NPU',
    # Assistant.SlmProbe, 2026-12-08: Notepad 761, Edge 1023-1047, Word 1133 tokens; +25%.
    [int]$MaxPromptLen = 1536,
    [string]$CacheDir = "$env:USERPROFILE\ovms-models\.ov_cache",
    [int]$Port = 8000
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Ovms)) { throw "No OVMS at $Ovms (pass -Ovms)." }
if (-not (Test-Path "$ModelPath\openvino_model.xml")) { throw "No exported model in $ModelPath (pass -ModelPath)." }
$setup = Join-Path (Split-Path $Ovms) 'setupvars.ps1'
if (Test-Path $setup) { . $setup | Out-Null }
New-Item -ItemType Directory -Force $CacheDir | Out-Null

$ovmsArgs = @(
    '--rest_port', $Port, '--rest_bind_address', '127.0.0.1',
    '--model_path', $ModelPath, '--model_name', $ModelName,
    '--task', 'text_generation', '--target_device', $Device,
    '--enable_prefix_caching', 'true', '--cache_dir', $CacheDir
)
# An NPU property: the GPU and CPU take any prompt length.
if ($Device -eq 'NPU') { $ovmsArgs += @('--max_prompt_len', $MaxPromptLen) }

Write-Host "Block 6b: $ModelName on $Device at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
& $Ovms @ovmsArgs
