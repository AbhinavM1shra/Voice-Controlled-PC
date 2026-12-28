# Downloads the models into ..\models and checks every file against pinned SHA-256 hashes.
#   Layer 2: Silero VAD 6.3 (MIT), from the official silero-vad 6.3 release on PyPI.
#   Layer 3: Parakeet TDT 0.6B v2 int8 (CC-BY-4.0, final transcripts, ~480 MB download) and the NeMo
#            FastConformer streaming 80 ms model (NGC Terms of Use, live captions, ~450 MB), both as
#            published by sherpa-onnx on its GitHub releases.
#            Parakeet Unified English 0.6B int8 (NVIDIA Open Model License, 663 MB, 28 Dec 2026), which the app uses
#            when it is there (understand.yaml speech.model), from Hugging Face at a pinned revision.
# Works in Windows PowerShell 5.1 and PowerShell 7. Needs tar.exe (built into Windows 10 1803+).
#
#   powershell -ExecutionPolicy Bypass -File scripts\get-models.ps1            # everything
#   powershell -ExecutionPolicy Bypass -File scripts\get-models.ps1 -NoLive    # skip live captions
#   powershell -ExecutionPolicy Bypass -File scripts\get-models.ps1 -VadOnly   # Layers 1-2 only
#   powershell -ExecutionPolicy Bypass -File scripts\get-models.ps1 -NoUnified # without Parakeet Unified (663 MB): the app then uses the v2
param(
    [switch]$NoLive,
    [switch]$NoUnified,
    [switch]$VadOnly
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest is many times slower with its progress bar
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$root = Split-Path -Parent $PSScriptRoot
$models = Join-Path $root 'models'
New-Item -ItemType Directory -Force -Path $models | Out-Null

function Test-Sha256([string]$Path, [string]$Expected) {
    (Test-Path $Path) -and ((Get-FileHash $Path -Algorithm SHA256).Hash -eq $Expected.ToUpperInvariant())
}

# ---- Layer 2: Silero VAD ----------------------------------------------------------------------
function Get-SileroVad {
    $wheelUrl = 'https://files.pythonhosted.org/packages/45/e4/5b8e7edbd7dd64c56a5f2b6794cef3479a9cf6953cd369386a94e5a45f21/silero_vad-6.3-py3-none-any.whl'
    $wheelSha = '4ac390372ab796e13051684f3f61bb87e2ee49ed947626285f4d55a19e6a3b90'
    $modelSha = 'f6f4407b41e05e277e7f5cfd9b9ae957b1dfe763c6076a934734c0b448e09b31'
    $target = Join-Path $models 'silero_vad.onnx'
    if (Test-Sha256 $target $modelSha) {
        Write-Host "Silero VAD already present: $target"
        return
    }
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString())
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try {
        $wheel = Join-Path $tmp 'silero_vad-6.3-py3-none-any.whl'
        Write-Host 'Downloading silero-vad 6.3 from PyPI...'
        Invoke-WebRequest -Uri $wheelUrl -OutFile $wheel -UseBasicParsing
        if (-not (Test-Sha256 $wheel $wheelSha)) { throw 'Downloaded package does not match its pinned SHA-256.' }

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $extracted = Join-Path $tmp 'silero_vad.onnx'
        $zip = [IO.Compression.ZipFile]::OpenRead($wheel)
        try {
            $entry = $zip.GetEntry('silero_vad/data/silero_vad.onnx')
            if ($null -eq $entry) { throw 'silero_vad.onnx not found in the package.' }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $extracted, $true)
        } finally {
            $zip.Dispose()
        }
        if (-not (Test-Sha256 $extracted $modelSha)) { throw 'Extracted model does not match its pinned SHA-256.' }
        Move-Item -Force $extracted $target
        Write-Host "Saved $target"
    } finally {
        Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
    }
}

# ---- Layer 3: sherpa-onnx model packages -----------------------------------------------------
# Each package is a .tar.bz2 whose top folder is $Folder; every file used is pinned by SHA-256
# (the archives themselves are sometimes re-packed upstream, the files are what matter).
function Get-SherpaModel([string]$Title, [string]$Url, [string]$Folder, [hashtable]$Files) {
    $dir = Join-Path $models $Folder
    $present = $true
    foreach ($name in $Files.Keys) {
        if (-not (Test-Sha256 (Join-Path $dir $name) $Files[$name])) { $present = $false; break }
    }
    if ($present) {
        Write-Host "$Title already present: $dir"
        return
    }
    $tar = Join-Path $env:SystemRoot 'System32\tar.exe'
    if (-not (Test-Path $tar)) { $tar = 'tar' }
    # Unpack next to the models, so the final move never crosses drives (Move-Item cannot move a folder across volumes).
    $tmp = Join-Path $models ('.download-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try {
        $archive = Join-Path $tmp "$Folder.tar.bz2"
        Write-Host "Downloading $Title (this is a large file)..."
        Invoke-WebRequest -Uri $Url -OutFile $archive -UseBasicParsing
        Write-Host "Extracting $Title..."
        & $tar -xjf $archive -C $tmp
        if ($LASTEXITCODE -ne 0) {
            # Windows 11's tar.exe reads .tar.bz2; Windows 10's lacks bzip2.
            throw "tar could not extract $archive. On Windows 10, extract it with 7-Zip into $models, then run this script again."
        }
        $unpacked = Join-Path $tmp $Folder
        foreach ($name in $Files.Keys) {
            if (-not (Test-Sha256 (Join-Path $unpacked $name) $Files[$name])) {
                throw "$Title`: $name does not match its pinned SHA-256. The upstream package may have changed; see models\README.md."
            }
        }
        if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
        Move-Item $unpacked $dir
        Write-Host "Saved $dir"
    } finally {
        Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
    }
}

Get-SileroVad
if ($VadOnly) { exit 0 }

Get-SherpaModel 'Parakeet TDT 0.6B v2 int8 (final transcripts)' `
    'https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8.tar.bz2' `
    'sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8' @{
        'encoder.int8.onnx' = '92a10bd9c23936ea0566c29f963bc57c2a5df4261b6a8921c39abea66557ca8b'
        'decoder.int8.onnx' = '4d097bae3bac5c96018d5293ba39f1b657296102b142affda40378f38b020f41'
        'joiner.int8.onnx'  = '77a29f3e5ac7d37074e0af465391b80f314015d5b97f0f90c6c7767f1d56f428'
        'tokens.txt'        = 'ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d'
    }

if (-not $NoUnified) {
    $unified = 'sherpa-onnx-nemo-parakeet-unified-en-0.6b-int8-non-streaming'
    $from = "https://huggingface.co/csukuangfj2/$unified/resolve/8a99bd99ad2c56dae89215b4523bfa090521a173"
    $pinned = [ordered]@{
        'encoder.int8.onnx'    = '8bc29bba33af21aabbfb181a1e256bf70af9e0865294653b6beb2623bb711e4c'
        'encoder.int8.weights' = 'f1cf4caab697aaa20988a590f8c85f9ad9f45858f5f80a5715e1aed758198523'
        'decoder.int8.onnx'    = 'a5e223392c90e75f8144cdb5eb95af7625db389e39edef2bd1a9c872b3298fe6'
        'joiner.int8.onnx'     = '869f43f7d24595c55581ad3bf249a935fb8a71389fbdaa7504b9f46f93140f8a'
        'tokens.txt'           = 'dc0b4584ab2e4ddbf888425c076c61b736e7356a015250db7d307e6f1a8188ff'
    }
    $dir = Join-Path $models $unified
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    foreach ($name in $pinned.Keys) {
        $file = Join-Path $dir $name
        if (Test-Sha256 $file $pinned[$name]) { continue }
        Write-Host "Downloading Parakeet Unified: $name..."
        Invoke-WebRequest -Uri "$from/$name" -OutFile "$file.part" -UseBasicParsing
        if (-not (Test-Sha256 "$file.part" $pinned[$name])) { throw "Parakeet Unified: $name does not match its pinned SHA-256." }
        Move-Item -Force "$file.part" $file
    }
    Write-Host "Parakeet Unified present: $dir"
}

if (-not $NoLive) {
    Get-SherpaModel 'FastConformer streaming 80 ms (live captions)' `
        'https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-80ms.tar.bz2' `
        'sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-80ms' @{
            'encoder.onnx' = '672783b1e666cda4ba17c884ef08069e70e33cd2ff3f406cb2f143c8fe92068b'
            'decoder.onnx' = '5aab6e8567aa2450df70c7e3e63f017b3130541397beb05aa7c284b007226490'
            'joiner.onnx'  = 'a25199ddaced87069fa8017ec58056e46fbdf8b9869b847116b3ba2273c6f5b4'
            'tokens.txt'   = '618dc110fc2213886b52e063ff42329bbdf37a266ca7705184090fa5f39f3131'
        }
}
Write-Host 'All models present.'
