<#
.SYNOPSIS
    Block 6b on the NPU: OpenVINO Model Server with a model exported for NPU, at
    http://127.0.0.1:8000/v1. Qwen3-4B with tool calls (default, issue 7), or Phi-4-mini (-Model Phi4).

.DESCRIPTION
    The NPU needs symmetric INT4. -Model Qwen3 is Qwen/Qwen3-4B exported channel-wise, as
    OpenVINO's NPU notes advise for models over 1B:
        optimum-cli export openvino -m Qwen/Qwen3-4B --weight-format int4 --sym --ratio 1.0 --group-size -1 <ModelPath>
    (about 8 GB of original weights are downloaded for the export; the result is about 2.3 GB).
    OVMS's own NPU demo pulls a ready export, OpenVINO/Qwen3-8B-int4-cw-ov; no 4B one was found
    on 9 Dec 2026, so the export above is the way. -Model Phi4 is microsoft/Phi-4-mini-instruct
    exported with --weight-format int4 --sym --ratio 1.0 --group-size 128, as before issue 7.

    Tool calls: --tool_parser hermes3 (Qwen3) or phi4 turns the model's calls into OpenAI
    tool_calls. OVMS gives no token probabilities on the NPU, which tool calls do not use anyway.

    The NPU compiles for a fixed prompt length: -MaxPromptLen must be above the longest 6b prompt
    (Assistant.SlmProbe --mode tool_calls counts it: the functions make the tool-call prompt
    longer than the menu one; 4096 is a guess until it is measured). The compiled model is kept in
    -CacheDir, so only the first start pays for compiling. -Device GPU serves the same model on the
    GPU, so the two can be compared with only the device changed. Runs in the foreground: Ctrl+C
    stops it. This script downloads nothing.

.EXAMPLE
    .\scripts\ovms-npu.ps1
.EXAMPLE
    .\scripts\ovms-npu.ps1 -Model Phi4 -MaxPromptLen 1536
.EXAMPLE
    .\scripts\ovms-npu.ps1 -Device GPU
#>
param(
    [ValidateSet('Qwen3', 'Phi4')][string]$Model = 'Qwen3',
    [string]$Ovms = "$env:USERPROFILE\ovms\ovms.exe",
    [string]$ModelPath = '',
    [ValidateSet('NPU', 'GPU', 'CPU')][string]$Device = 'NPU',
    # Phi-4-mini menu, Assistant.SlmProbe 2026-12-08: Notepad 761, Edge 1023-1047, Word 1133 tokens; +25% = 1536.
    # Qwen3-4B tool calls: not measured yet (run Assistant.SlmProbe --mode tool_calls on the GPU first).
    [int]$MaxPromptLen = 0,
    [string]$CacheDir = "$env:USERPROFILE\ovms-models\.ov_cache",
    [int]$Port = 8000
)
$ErrorActionPreference = 'Stop'
if ($Model -eq 'Qwen3') {
    if (-not $ModelPath) { $ModelPath = "$env:USERPROFILE\ovms-models\npu\Qwen3-4B-int4-sym-cw" }
    $ModelName = 'Qwen3-4B-int4-sym-cw'
    $parser = @('--tool_parser', 'hermes3', '--reasoning_parser', 'qwen3')
    if ($MaxPromptLen -le 0) { $MaxPromptLen = 4096 }
    $export = "optimum-cli export openvino -m Qwen/Qwen3-4B --weight-format int4 --sym --ratio 1.0 --group-size -1 `"$ModelPath`""
} else {
    if (-not $ModelPath) { $ModelPath = "$env:USERPROFILE\ovms-models\npu\Phi-4-mini-instruct-int4-sym-g128" }
    $ModelName = 'Phi-4-mini-instruct-int4-sym-g128'
    $parser = @('--tool_parser', 'phi4')
    if ($MaxPromptLen -le 0) { $MaxPromptLen = 1536 }
    $export = "optimum-cli export openvino -m microsoft/Phi-4-mini-instruct --weight-format int4 --sym --ratio 1.0 --group-size 128 `"$ModelPath`""
}
if (-not (Test-Path $Ovms)) { throw "No OVMS at $Ovms (pass -Ovms)." }
if (-not (Test-Path "$ModelPath\openvino_model.xml")) { throw "No exported model in $ModelPath (pass -ModelPath). Export it once:`n  $export" }
$setup = Join-Path (Split-Path $Ovms) 'setupvars.ps1'
if (Test-Path $setup) { . $setup | Out-Null }
New-Item -ItemType Directory -Force $CacheDir | Out-Null

$ovmsArgs = @(
    '--rest_port', $Port, '--rest_bind_address', '127.0.0.1',
    '--model_path', $ModelPath, '--model_name', $ModelName,
    '--task', 'text_generation', '--target_device', $Device,
    '--enable_prefix_caching', 'true', '--cache_dir', $CacheDir
) + $parser
# An NPU property: the GPU and CPU take any prompt length.
if ($Device -eq 'NPU') { $ovmsArgs += @('--max_prompt_len', $MaxPromptLen) }

Write-Host "Block 6b: $ModelName on $Device at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
& $Ovms @ovmsArgs
