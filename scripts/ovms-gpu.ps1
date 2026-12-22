<#
.SYNOPSIS
    Block 6b: OpenVINO Model Server on the Arc GPU, at http://127.0.0.1:8000/v1. Qwen3-4B with
    tool calls (default, issue 7), the same model in int8 (-Model Qwen3Int8), Phi-4-mini for the
    menu (-Model Phi4), or the fine-tuned Phi-4-mini menu model (-Model Phi4Menu).

.DESCRIPTION
    -Model Qwen3 (plans with tool calls): OpenVINO/Qwen3-4B-int4-ov (INT4 symmetric, group size 128,
    AWQ; about 2.3 GB; needs OpenVINO / OVMS 2026.0 or newer). OVMS parses the model's calls
    into OpenAI tool_calls with its hermes3 tool parser (the parser its docs give for Qwen3) and
    keeps any <think> text apart with the qwen3 reasoning parser; Part 2 also turns thinking off
    per request. This script does not download anything: if the model is not there it prints the
    one command that pulls it and stops. If the model was pulled without the tool parser, it says
    so and prints the command that rewrites its graph.pbtxt.

    -Model Qwen3Int8 (16 Dec 2026): OpenVINO/Qwen3-4B-int8-ov (about 4 GB), served the same way. The int4
    model writes stray tokens where </tool_call> belongs and sometimes ends its answer at once
    (scripts\test-slm.ps1 -Repeat 10); this is for measuring whether int8 does better.

    -Model Phi4 (menu): OpenVINO/Phi-4-mini-instruct-int4-ov with the graph.pbtxt in its
    own folder, as Block 6b used before issue 7. Nothing in that folder is changed.

    -Model Phi4Menu (menu, 10 Dec 2026): the fine-tuned menu model (
    microsoft/Phi-4-mini-instruct with the 6b adapter merged, int4 symmetric, group 128)
    from <Repository>\phi4mini-menu-int4-sym-g128, served as "phi4mini-menu" with prefix caching
    and a compiled-model cache (-CacheDir). When that folder is missing it says so and serves
    -Model Phi4 instead, so a test of the fine-tuned model never runs on the base model unnoticed.

    Models are read from models\ at the top of the repo (git ignores it); -Repository <dir> is another folder.

    One model at a time: with Qwen3 served, Part 2 uses it for the menu too (when a request with
    tools is refused). The voice console starts this script itself, with its defaults, when
    nothing answers at slm.openvino_endpoint. Runs in the foreground: Ctrl+C stops it.
    data/understand.yaml (slm.openvino_endpoint) points Part 2 here; with no server running,
    everything works grammar-only.

.EXAMPLE
    .\scripts\ovms-gpu.ps1
.EXAMPLE
    .\scripts\ovms-gpu.ps1 -Model Qwen3Int8
.EXAMPLE
    .\scripts\ovms-gpu.ps1 -Model Phi4
.EXAMPLE
    .\scripts\ovms-gpu.ps1 -Model Phi4Menu
#>
param(
    [ValidateSet('Qwen3', 'Qwen3Int8', 'Phi4', 'Phi4Menu')][string]$Model = 'Qwen3',
    [string]$Ovms = "$env:USERPROFILE\ovms\ovms.exe",
    [string]$Repository,
    [string]$CacheDir,
    [int]$Port = 8000
)
$ErrorActionPreference = 'Stop'

# The models are in models\ at the top of the repo. The app runs a copy of this script from its bin
# folder, so look upwards for the repo.
if (-not $Repository) {
    $root = $PSScriptRoot
    while ($root -and -not (Test-Path (Join-Path $root 'Assistant.slnx'))) { $root = Split-Path $root }
    if (-not $root) { $root = Split-Path $PSScriptRoot }
    $Repository = Join-Path $root 'models'
    # 17 Dec 2026: models pulled with ovms --pull may live in %USERPROFILE%\ovms-models instead.
    $userModels = Join-Path $env:USERPROFILE 'ovms-models'
    if (-not (Test-Path (Join-Path $Repository 'OpenVINO\Qwen3-4B-int4-ov\graph.pbtxt')) -and
        -not (Test-Path (Join-Path $Repository 'OpenVINO\Qwen3-4B-int8-ov\graph.pbtxt')) -and (Test-Path $userModels)) {
        $Repository = $userModels
    }
}
# 17 Dec 2026: with no -Model given (the voice app's own start), the int8 Qwen3-4B is used when it is there:
# it plans right about twice as often as int4 (scripts\test-slm.ps1 -Repeat 10: 82% against 42%), a bit slower.
if (-not $PSBoundParameters.ContainsKey('Model') -and (Test-Path (Join-Path $Repository 'OpenVINO\Qwen3-4B-int8-ov\graph.pbtxt'))) {
    $Model = 'Qwen3Int8'
}
if (-not $CacheDir) { $CacheDir = Join-Path $Repository '.ov_cache' }

if (-not (Test-Path $Ovms)) { throw "No OVMS at $Ovms (pass -Ovms)." }
$setup = Join-Path (Split-Path $Ovms) 'setupvars.ps1'
if (Test-Path $setup) { . $setup | Out-Null }

# 22 Dec 2026: the size of the server's prompt cache, at http://127.0.0.1:$Port/metrics (numbers only). The voice app
# writes it to logs\cache.
$metrics = '--metrics_enable', '--metrics_list', 'ovms_kv_cache_size_bytes,ovms_kv_cache_utilization_percent'

if ($Model -eq 'Phi4Menu') {
    $name = 'phi4mini-menu'
    $path = Join-Path $Repository 'phi4mini-menu-int4-sym-g128'
    if (Test-Path "$path\openvino_model.xml") {
        New-Item -ItemType Directory -Force $CacheDir | Out-Null
        Write-Host "Block 6b (menu): $name (fine-tuned) on GPU at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
        & $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --model_path $path --model_name $name `
            --task text_generation --target_device GPU --enable_prefix_caching true --cache_dir $CacheDir @metrics
        return
    }
    Write-Host "No fine-tuned model in $path, so serving -Model Phi4 (base, not fine-tuned) instead."
    $Model = 'Phi4'
}

if ($Model -eq 'Phi4') {
    $name = 'OpenVINO/Phi-4-mini-instruct-int4-ov'
    $path = Join-Path $Repository $name
    if (-not (Test-Path "$path\graph.pbtxt")) { throw "No graph.pbtxt in $path (pass -Repository)." }
    Write-Host "Block 6b (menu): $name on GPU at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
    & $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --model_path $path --model_name $name @metrics
    return
}

$name = if ($Model -eq 'Qwen3Int8') { 'OpenVINO/Qwen3-4B-int8-ov' } else { 'OpenVINO/Qwen3-4B-int4-ov' }
$size = if ($Model -eq 'Qwen3Int8') { '4 GB' } else { '2.3 GB' }
$path = Join-Path $Repository $name
$pull = "& `"$Ovms`" --pull --source_model $name --model_repository_path `"$Repository`" " +
        '--task text_generation --target_device GPU --tool_parser hermes3 --reasoning_parser qwen3 --enable_prefix_caching true'
if (-not (Test-Path "$path\graph.pbtxt")) {
    throw "No $name in $Repository. Download it once (about $size from Hugging Face):`n  $pull"
}
if (-not (Select-String -Path "$path\graph.pbtxt" -Pattern 'tool_parser' -Quiet)) {
    throw "$path\graph.pbtxt has no tool parser, so tool calls would come back as text. Rewrite the graph (no new download):`n  $pull --overwrite_models"
}
Write-Host "Block 6b (tool calls): $name on GPU at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
& $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --model_path $path --model_name $name @metrics
