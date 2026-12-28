<#
.SYNOPSIS
    Block 6b: OpenVINO Model Server on the Arc GPU, at http://127.0.0.1:8000/v1. Qwen3.5-4B, which
    plans with tool calls and also reads images (vision, 17 Dec 2026), when it is downloaded, else
    Qwen3-4B (text only) in int8 when that is downloaded (-Model Qwen3Int8), else in int4 (-Model Qwen3);
    Phi-4-mini for the menu (-Model Phi4), or the fine-tuned Phi-4-mini menu model (-Model Phi4Menu).

.DESCRIPTION
    -Model Auto (default): Qwen35 when Qwen3.5-4B is in models\OpenVINO, else Qwen3Int8 when that is there,
    else Qwen3 (and it prints the command that downloads Qwen3.5-4B). Both is only served when asked for.

    -Model Both (17 Dec 2026): Qwen3-4B (plans from text) and Qwen3.5-4B (reads the window) on one
    port, from a generated OVMS config (<CacheDir>\ovms-both.json). The app sends text requests to
    slm.tool_model's first served model and requests with a picture to slm.vision.model.
    Measured 17 Dec 2026 as mixed (Qwen3-4B planned "make the text bigger" wrongly), so not the default;
    to use it, also set slm.tool_model: qwen3-4b, qwen3.5-4b in data\understand.yaml.

    -Model Qwen35 (plans with tool calls and sees the window): OpenVINO/Qwen3.5-4B-int4-ov (INT4
    asymmetric, group size 128; about 3 GB; needs OVMS 2026.4 or newer, 2026.5 recommended). Served as
    a vision-language pipeline (VLM_CB) with the qwen3coder tool parser (Qwen3.5 writes its calls in the
    Qwen3-Coder form) and the qwen3 reasoning parser; Part 2 turns thinking off per request.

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
    .\scripts\ovms-gpu.ps1 -Model Qwen3
.EXAMPLE
    .\scripts\ovms-gpu.ps1 -Model Phi4
.EXAMPLE
    .\scripts\ovms-gpu.ps1 -Model Phi4Menu
#>
param(
    [ValidateSet('Auto', 'Both', 'Qwen35', 'Qwen3', 'Qwen3Int8', 'Phi4', 'Phi4Menu')][string]$Model = 'Auto',
    [string]$Ovms = "$env:USERPROFILE\ovms\ovms.exe",
    [string]$Repository,
    [string]$CacheDir,
    [int]$Port = 8000,
    # Prompt tokens read in one go (Qwen35). 19 Dec 2026, 82 planner commands on the Arc 140V: 2048 gave a median of
    # 582 ms, OVMS's own default of 256 gave 666 and 732 ms, with the same score. 0 = what the model's graph says.
    [int]$MaxBatchedTokens = 2048,
    # Qwen3 and Qwen3Int8: Abhinav's prompt reuse for Qwen3.5-4B, a saved state every 16 cache blocks in a fixed 1 GB. Off: Qwen3-4B reuses
    # its prompts without it. 28 Dec 2026, int8, 260 planner sentences: as fast (0.49 s), as good (220 against 222 right), 600 MB more memory.
    [switch]$PromptReuse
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
    $here = 'Qwen3.5-4B-int4-ov', 'Qwen3-4B-int8-ov', 'Qwen3-4B-int4-ov' |
        Where-Object { Test-Path (Join-Path $Repository "OpenVINO\$_\graph.pbtxt") }
    if (-not $here -and (Test-Path $userModels)) { $Repository = $userModels }
}
if (-not $CacheDir) { $CacheDir = Join-Path $Repository '.ov_cache' }

if (-not (Test-Path $Ovms)) { throw "No OVMS at $Ovms (pass -Ovms)." }
$setup = Join-Path (Split-Path $Ovms) 'setupvars.ps1'
if (Test-Path $setup) { . $setup | Out-Null }

# 22 Dec 2026: the size of the server's prompt cache, at http://127.0.0.1:$Port/metrics (numbers only). The voice app
# writes it to logs\cache.
$metrics = '--metrics_enable', '--metrics_list', 'ovms_kv_cache_size_bytes,ovms_kv_cache_utilization_percent'

$qwen35 = 'OpenVINO/Qwen3.5-4B-int4-ov'
$qwen35Path = Join-Path $Repository $qwen35
$qwen35Pull = "& `"$Ovms`" --pull --source_model $qwen35 --model_repository_path `"$Repository`" " +
        '--task text_generation --pipeline_type VLM_CB --target_device GPU --tool_parser qwen3coder --reasoning_parser qwen3 --enable_prefix_caching true'
if ($Model -eq 'Auto') {
    if (Test-Path "$qwen35Path\graph.pbtxt") { $Model = 'Qwen35' }
    else {
        Write-Host "Qwen3.5-4B (reads images, so block 6b can see the window) is not downloaded; serving Qwen3-4B (text only)."
        Write-Host "To get Qwen3.5-4B once (about 3 GB, needs OVMS 2026.4 or newer):`n  $qwen35Pull"
        # 17 Dec 2026: int8 when it is there: with the old planner (slm.planner: v1) it planned right about twice as
        # often as int4 (scripts\test-slm.ps1 -Repeat 10: 82% against 42%), a bit slower.
        $Model = if (Test-Path (Join-Path $Repository 'OpenVINO\Qwen3-4B-int8-ov\graph.pbtxt')) { 'Qwen3Int8' } else { 'Qwen3' }
    }
}

$qwen3 = 'OpenVINO/Qwen3-4B-int4-ov'
$qwen3Path = Join-Path $Repository $qwen3
$qwen3Pull = "& `"$Ovms`" --pull --source_model $qwen3 --model_repository_path `"$Repository`" " +
        '--task text_generation --target_device GPU --tool_parser hermes3 --reasoning_parser qwen3 --enable_prefix_caching true'

if ($Model -eq 'Both') {
    # Two models on one port (17 Dec 2026): Qwen3-4B plans from text (LLM pipeline, hermes3), Qwen3.5-4B
    # reads the window when a request carries a picture (VLM_CB, qwen3coder). The app picks per request
    # (slm.tool_model for text, slm.vision.model for pictures). OVMS serves several from a config file.
    foreach ($m in @(@{ Name = $qwen3; Path = $qwen3Path; Pull = $qwen3Pull }, @{ Name = $qwen35; Path = $qwen35Path; Pull = $qwen35Pull })) {
        if (-not (Test-Path "$($m.Path)\graph.pbtxt")) { throw "No $($m.Name) in $Repository. Download it once:`n  $($m.Pull)" }
        if (-not (Select-String -Path "$($m.Path)\graph.pbtxt" -Pattern 'tool_parser' -Quiet)) {
            throw "$($m.Path)\graph.pbtxt has no tool parser, so tool calls would come back as text. Rewrite the graph (no new download):`n  $($m.Pull) --overwrite_models"
        }
    }
    New-Item -ItemType Directory -Force $CacheDir | Out-Null
    $config = Join-Path $CacheDir 'ovms-both.json'
    @{ model_config_list = @(); mediapipe_config_list = @(
            @{ name = $qwen3; base_path = $qwen3Path },
            @{ name = $qwen35; base_path = $qwen35Path })
        # As $metrics: with a config file the server takes them here only (with the switches it stops at once).
        monitoring = @{ metrics = @{ enable = $true; metrics_list = @('ovms_kv_cache_size_bytes', 'ovms_kv_cache_utilization_percent') } } } | ConvertTo-Json -Depth 5 | Set-Content -Encoding ascii $config
    Write-Host "Block 6b: $qwen3 (plans from text) and $qwen35 (sees the window) on GPU at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
    & $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --config_path $config --cache_dir $CacheDir
    return
}

if ($Model -eq 'Qwen35') {
    if (-not (Test-Path "$qwen35Path\graph.pbtxt")) {
        throw "No $qwen35 in $Repository. Download it once (about 3 GB from Hugging Face; OVMS 2026.4 or newer):`n  $qwen35Pull"
    }
    if (-not (Select-String -Path "$qwen35Path\graph.pbtxt" -Pattern 'tool_parser' -Quiet)) {
        throw "$qwen35Path\graph.pbtxt has no tool parser, so tool calls would come back as text. Rewrite the graph (no new download):`n  $qwen35Pull --overwrite_models"
    }
    New-Item -ItemType Directory -Force $CacheDir | Out-Null
    $served = $qwen35Path
    if ($MaxBatchedTokens -gt 0) {
        # The model's graph with this one setting added, in a temp folder: the model's own folder is not changed.
        $graph = [IO.File]::ReadAllText((Join-Path (Resolve-Path $qwen35Path) 'graph.pbtxt'))
        $weights = (Resolve-Path $qwen35Path).Path.Replace('\', '/')
        if ($graph -match 'models_path:\s*"\./"' -and $graph -notmatch 'max_num_batched_tokens') {
            $graph = $graph -replace 'models_path:\s*"\./"', "models_path: `"$weights`", max_num_batched_tokens: $MaxBatchedTokens"
            $served = Join-Path ([IO.Path]::GetTempPath()) 'assistant-ovms-qwen35'
            New-Item -ItemType Directory -Force $served | Out-Null
            [IO.File]::WriteAllText((Join-Path $served 'graph.pbtxt'), $graph)
        }
        else { Write-Host "The model's graph.pbtxt sets its own batch size or path; served as it is." }
    }
    Write-Host "Block 6b (tool calls, sees the window): $qwen35 on GPU at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
    & $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --model_path $served --model_name $qwen35 --cache_dir $CacheDir @metrics
    return
}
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
$served = $path
if ($PromptReuse) {
    # The model's graph with the two settings, in a temp folder: the model's own folder is not changed.
    $graph = [IO.File]::ReadAllText((Join-Path (Resolve-Path $path) 'graph.pbtxt'))
    $weights = (Resolve-Path $path).Path.Replace('\', '/')
    if ($graph -match 'models_path:\s*"\./"' -and $graph -match 'enable_prefix_caching:\s*true') {
        $graph = $graph -replace 'models_path:\s*"\./"', "models_path: `"$weights`""
        if ($graph -notmatch 'cache_interval_multiplier') { $graph = $graph -replace 'enable_prefix_caching:\s*true', 'enable_prefix_caching: true, cache_interval_multiplier: 16' }
        $graph = $graph -replace 'cache_size:\s*0\b', 'cache_size: 1'
        $served = Join-Path ([IO.Path]::GetTempPath()) "assistant-ovms-$($Model.ToLowerInvariant())"
        New-Item -ItemType Directory -Force $served | Out-Null
        [IO.File]::WriteAllText((Join-Path $served 'graph.pbtxt'), $graph)
    }
    else { Write-Host "The model's graph.pbtxt has no prompt cache or a path of its own; served as it is." }
}
Write-Host "Block 6b (tool calls): $name on GPU at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
& $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --model_path $served --model_name $name @metrics
