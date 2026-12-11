<#
.SYNOPSIS
    Block 6b: OpenVINO Model Server on the Arc GPU, at http://127.0.0.1:8000/v1. Qwen3-4B with
    tool calls (default, issue 7), Phi-4-mini for the menu (-Model Phi4), or the fine-tuned
    Phi-4-mini menu model (-Model Phi4Menu).

.DESCRIPTION
    -Model Qwen3 (slm.mode tool_calls): OpenVINO/Qwen3-4B-int4-ov (INT4 symmetric, group size 128,
    AWQ; about 2.3 GB; needs OpenVINO / OVMS 2026.0 or newer). OVMS parses the model's calls
    into OpenAI tool_calls with its hermes3 tool parser (the parser its docs give for Qwen3) and
    keeps any <think> text apart with the qwen3 reasoning parser; Part 2 also turns thinking off
    per request. This script does not download anything: if the model is not there it prints the
    one command that pulls it and stops. If the model was pulled without the tool parser, it says
    so and prints the command that rewrites its graph.pbtxt.

    -Model Qwen35 (10 Dec 2026, experiment): Qwen/Qwen3.5-4B converted on this laptop to OpenVINO
    INT4 (symmetric, group size 128) with optimum-intel, as an image-text-to-text model (the only
    export optimum-intel offers for it), served by OVMS's VLM pipeline. Its tool calls are
    Qwen3-Coder XML, so its graph uses the qwen3coder tool parser (hermes3 returns no calls) and
    the qwen3 reasoning parser. Folder: <Repository>\Qwen3.5-4B-int4-ov, about 3.4 GB; served as
    Qwen3.5-4B-int4-ov, so slm.tool_model qwen3.5-4b. Slower than Qwen3-4B (1.6 s against
    0.66 s a call), so Qwen3 stays the default. README "Qwen3.5-4B on the GPU" has the commands.

    -Guided (Phase 1, 10 Dec 2026): serve the same model with tool-guided generation, so every
    tool call is forced to match its JSON schema (OVMS enable_tool_guided_generation; works with
    the hermes3 and qwen3coder parsers). The model's own graph.pbtxt is not changed: a copy with
    the option on is written to <model folder>-guided, pointing at the same model files, and that
    copy is served under the same name, so nothing else needs to change. Without -Guided the
    server runs exactly as before. Qwen3 and Qwen35 only.

    -Model Phi4 (slm.mode menu): OpenVINO/Phi-4-mini-instruct-int4-ov with the graph.pbtxt in its
    own folder, as Block 6b used before issue 7. Nothing in that folder is changed.

    -Model Phi4Menu (slm.mode menu, 10 Dec 2026): the fine-tuned menu model (tools/slm-dataset,
    run 1: microsoft/Phi-4-mini-instruct with the 6b adapter merged, int4 symmetric, group 128)
    from <Repository>\phi4mini-menu-int4-sym-g128, served as "phi4mini-menu" with prefix caching
    and a compiled-model cache (-CacheDir). When that folder is missing it says so and serves
    -Model Phi4 instead, so a test of the fine-tuned model never runs on the base model unnoticed.

    One model at a time: with Qwen3 served, Part 2 uses it for the menu too (when a request with
    tools is refused). The voice console starts this script itself, with its defaults, when
    nothing answers at slm.openvino_endpoint. Runs in the foreground: Ctrl+C stops it.
    data/understand.yaml (slm.openvino_endpoint) points Part 2 here; with no server running,
    everything works grammar-only.

.EXAMPLE
    .\scripts\ovms-gpu.ps1
.EXAMPLE
    .\scripts\ovms-gpu.ps1 -Model Phi4
.EXAMPLE
    .\scripts\ovms-gpu.ps1 -Model Phi4Menu
.EXAMPLE
    .\scripts\ovms-gpu.ps1 -Guided
#>
param(
    [ValidateSet('Qwen3', 'Qwen35', 'Phi4', 'Phi4Menu')][string]$Model = 'Qwen3',
    [string]$Ovms = "$env:USERPROFILE\ovms\ovms.exe",
    [string]$Repository = "$env:USERPROFILE\ovms-models",
    [string]$CacheDir = "$env:USERPROFILE\ovms-models\.ov_cache",
    [int]$Port = 8000,
    [switch]$Guided
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Ovms)) { throw "No OVMS at $Ovms (pass -Ovms)." }
$setup = Join-Path (Split-Path $Ovms) 'setupvars.ps1'
if (Test-Path $setup) { . $setup | Out-Null }

# -Guided: a copy of the model's graph with enable_tool_guided_generation on, in <path>-guided.
# The original graph.pbtxt is only read. Returns the folder to serve.
function Use-GuidedGraph([string]$path) {
    $guided = "$path-guided"
    New-Item -ItemType Directory -Force -Path $guided | Out-Null
    $graph = Get-Content -Raw -Path "$path\graph.pbtxt"
    $absolute = ($path -replace '\\', '/')
    $graph = [regex]::Replace($graph, 'models_path:\s*"[^"]*"', "models_path: `"$absolute`"")
    if ($graph -match 'enable_tool_guided_generation') {
        $graph = [regex]::Replace($graph, 'enable_tool_guided_generation:\s*\w+', 'enable_tool_guided_generation: true')
    } elseif ($graph -match 'tool_parser:[^\r\n]*') {
        $graph = [regex]::Replace($graph, '(?m)^([ \t]*)(tool_parser:[^\r\n]*)', "`$1`$2`r`n`$1enable_tool_guided_generation: true")
    } else {
        throw "$path\graph.pbtxt has no tool_parser: tool-guided generation needs one."
    }
    Set-Content -Path "$guided\graph.pbtxt" -Value $graph -NoNewline
    Write-Host "  -Guided: serving $guided\graph.pbtxt (tool calls forced to match their schema); $path is unchanged"
    return $guided
}

if ($Model -eq 'Phi4Menu') {
    $name = 'phi4mini-menu'
    $path = Join-Path $Repository 'phi4mini-menu-int4-sym-g128'
    if (Test-Path "$path\openvino_model.xml") {
        New-Item -ItemType Directory -Force $CacheDir | Out-Null
        Write-Host "Block 6b (menu): $name (fine-tuned) on GPU at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
        & $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --model_path $path --model_name $name `
            --task text_generation --target_device GPU --enable_prefix_caching true --cache_dir $CacheDir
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
    & $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --model_path $path --model_name $name
    return
}

if ($Model -eq 'Qwen35') {
    $name = 'Qwen3.5-4B-int4-ov'
    $path = Join-Path $Repository $name
    if (-not (Test-Path "$path\graph.pbtxt")) {
        throw "No graph.pbtxt in $path. Convert the model first (README `"Qwen3.5-4B on the GPU`"), then:`n  & `"$Ovms`" --configure --model_path `"$path`" --task text_generation --target_device GPU --tool_parser qwen3coder --reasoning_parser qwen3 --enable_prefix_caching true"
    }
    if ($Guided) { $path = Use-GuidedGraph $path }
    Write-Host "Block 6b (tool calls): $name on GPU at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
    & $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --model_path $path --model_name $name
    return
}

$name = 'OpenVINO/Qwen3-4B-int4-ov'
$path = Join-Path $Repository $name
$pull = "& `"$Ovms`" --pull --source_model $name --model_repository_path `"$Repository`" " +
        '--task text_generation --target_device GPU --tool_parser hermes3 --reasoning_parser qwen3 --enable_prefix_caching true'
if (-not (Test-Path "$path\graph.pbtxt")) {
    throw "No $name in $Repository. Download it once (about 2.3 GB from Hugging Face):`n  $pull"
}
if (-not (Select-String -Path "$path\graph.pbtxt" -Pattern 'tool_parser' -Quiet)) {
    throw "$path\graph.pbtxt has no tool parser, so tool calls would come back as text. Rewrite the graph (no new download):`n  $pull --overwrite_models"
}
if ($Guided) { $path = Use-GuidedGraph $path }
Write-Host "Block 6b (tool calls): $name on GPU at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
& $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --model_path $path --model_name $name
