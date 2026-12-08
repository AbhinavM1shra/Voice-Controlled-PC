<#
.SYNOPSIS
    Block 6b: OpenVINO Model Server with Phi-4-mini on the Arc GPU, at http://127.0.0.1:8000/v1.

.DESCRIPTION
    The model Block 6b has used so far: OpenVINO/Phi-4-mini-instruct-int4-ov (AWQ int4,
    asymmetric, group size 64), served with the graph.pbtxt in its own folder (device GPU, prefix
    caching on). Nothing in that folder is changed. Runs in the foreground: Ctrl+C stops it.
    data/understand.yaml (slm.openvino_endpoint) points Part 2 here; with no server running,
    everything works grammar-only.

.EXAMPLE
    .\scripts\ovms-gpu.ps1
#>
param(
    [string]$Ovms = "$env:USERPROFILE\ovms\ovms.exe",
    [string]$ModelPath = "$env:USERPROFILE\ovms-models\OpenVINO\Phi-4-mini-instruct-int4-ov",
    [string]$ModelName = 'OpenVINO/Phi-4-mini-instruct-int4-ov',
    [int]$Port = 8000
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Ovms)) { throw "No OVMS at $Ovms (pass -Ovms)." }
if (-not (Test-Path "$ModelPath\graph.pbtxt")) { throw "No graph.pbtxt in $ModelPath (pass -ModelPath)." }
$setup = Join-Path (Split-Path $Ovms) 'setupvars.ps1'
if (Test-Path $setup) { . $setup | Out-Null }

Write-Host "Block 6b: $ModelName on GPU at http://127.0.0.1:$Port/v1 (Ctrl+C stops it)"
& $Ovms --rest_port $Port --rest_bind_address 127.0.0.1 --model_path $ModelPath --model_name $ModelName
