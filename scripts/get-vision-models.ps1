# Downloads the vision lane's models (gesture control, --gesture) into ..\models\vision and checks every file
# against pinned SHA-256 hashes. Not needed without --gesture. Licences: docs\models.md.
#   face_landmarker.task     BlazeFace short range, Face Mesh v2 (478 landmarks), blendshapes v2 (52 scores)
#   hand_landmarker.task     palm detector, hand landmarks (21) (--gesture=all, --gesture=hands)
#   gesture_recognizer.task  gesture embedder and canned classifier (--gesture=all, --gesture=hands)
# All three from Google's MediaPipe model bucket, float16, version 1. The .task files are zip archives; the
# .tflite files inside are what the lane loads (OpenVINO reads TensorFlow Lite directly); the .task files are kept
# too, for tools\vision-check (MediaPipe's own Python package loads them).
# Works in Windows PowerShell 5.1 and PowerShell 7.
#
#   powershell -ExecutionPolicy Bypass -File scripts\get-vision-models.ps1
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest is many times slower with its progress bar
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = Split-Path -Parent $PSScriptRoot
$target = Join-Path (Join-Path $root 'models') 'vision'
New-Item -ItemType Directory -Force -Path $target | Out-Null
$bucket = 'https://storage.googleapis.com/mediapipe-models'

function Get-Sha256Bytes([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { -join ($sha.ComputeHash($Bytes) | ForEach-Object { $_.ToString('x2') }) } finally { $sha.Dispose() }
}

function Test-Sha256([string]$Path, [string]$Expected) {
    (Test-Path $Path) -and ((Get-FileHash $Path -Algorithm SHA256).Hash -eq $Expected.ToUpperInvariant())
}

function Read-Entry($Zip, [string]$Name) {
    $entry = $Zip.GetEntry($Name)
    if ($null -eq $entry) { throw "$Name not found in the archive." }
    $stream = $entry.Open()
    try {
        $memory = New-Object IO.MemoryStream
        $stream.CopyTo($memory)
        , $memory.ToArray()
    } finally {
        $stream.Dispose()
    }
}

# One bundle: its own hash, then each file taken out of it (a path with '/' is inside a nested .task).
function Get-Bundle([string]$Title, [string]$Path, [string]$BundleSha, [hashtable]$Files) {
    $present = Test-Sha256 (Join-Path $target $Title) $BundleSha
    foreach ($out in $Files.Keys) {
        if (-not (Test-Sha256 (Join-Path $target $out) $Files[$out].Sha)) { $present = $false; break }
    }
    if ($present) {
        Write-Host "$Title already present: $target"
        return
    }
    Write-Host "Downloading $Title..."
    $bytes = (Invoke-WebRequest -Uri "$bucket/$Path" -UseBasicParsing).Content
    if ((Get-Sha256Bytes $bytes) -ne $BundleSha) { throw "$Title does not match its pinned SHA-256." }
    [IO.File]::WriteAllBytes((Join-Path $target $Title), $bytes)
    $zip = New-Object IO.Compression.ZipArchive((New-Object IO.MemoryStream(, $bytes)), [IO.Compression.ZipArchiveMode]::Read)
    try {
        foreach ($out in $Files.Keys) {
            $from = $Files[$out].From
            $parts = $from.Split('/')
            if ($parts.Count -eq 1) {
                $data = Read-Entry $zip $from
            } else {
                $inner = New-Object IO.Compression.ZipArchive((New-Object IO.MemoryStream(, (Read-Entry $zip $parts[0]))), [IO.Compression.ZipArchiveMode]::Read)
                try { $data = Read-Entry $inner $parts[1] } finally { $inner.Dispose() }
            }
            if ((Get-Sha256Bytes $data) -ne $Files[$out].Sha) { throw "$from in $Title does not match its pinned SHA-256." }
            [IO.File]::WriteAllBytes((Join-Path $target $out), $data)
            Write-Host "  saved $out"
        }
    } finally {
        $zip.Dispose()
    }
}

Get-Bundle 'face_landmarker.task' 'face_landmarker/face_landmarker/float16/1/face_landmarker.task' `
    '64184e229b263107bc2b804c6625db1341ff2bb731874b0bcc2fe6544e0bc9ff' @{
    'face_detector.tflite'           = @{ From = 'face_detector.tflite';           Sha = 'b4578f35940bf5a1a655214a1cce5cab13eba73c1297cd78e1a04c2380b0152f' }
    'face_landmarks_detector.tflite' = @{ From = 'face_landmarks_detector.tflite'; Sha = 'c7d54204ce0448474c7f3fa9af494787c0965cbdd6f20fc72867e43046bd43d5' }
    'face_blendshapes.tflite'        = @{ From = 'face_blendshapes.tflite';        Sha = '4f36dded049db18d76048567439b2a7f58f1daabc00d78bfe8f3ad396a2d2082' }
}
Get-Bundle 'hand_landmarker.task' 'hand_landmarker/hand_landmarker/float16/1/hand_landmarker.task' `
    'fbc2a30080c3c557093b5ddfc334698132eb341044ccee322ccf8bcf3607cde1' @{
    'hand_detector.tflite'           = @{ From = 'hand_detector.tflite';           Sha = '945f713bc23570bd4ed60f848c401dc8eaf95713183d43ba14cf12e467d27a7d' }
    'hand_landmarks_detector.tflite' = @{ From = 'hand_landmarks_detector.tflite'; Sha = '6acda74af3fbf40e68265c20c7394b2bad81a16a481dcd79ad7a081887c3d6b9' }
}
Get-Bundle 'gesture_recognizer.task' 'gesture_recognizer/gesture_recognizer/float16/1/gesture_recognizer.task' `
    '97952348cf6a6a4915c2ea1496b4b37ebabc50cbbf80571435643c455f2b0482' @{
    'gesture_embedder.tflite'          = @{ From = 'hand_gesture_recognizer.task/gesture_embedder.tflite';          Sha = '54abe78de1d1cd5e3cdaa0dab01db18e3ec7e09a76e7c3b5fa278572f7a60977' }
    'canned_gesture_classifier.tflite' = @{ From = 'hand_gesture_recognizer.task/canned_gesture_classifier.tflite'; Sha = '62a87ded76da05155f6a59c8babb4c537c138c25138b29450fb030e207a5c0e9' }
}
Write-Host "Vision models ready in $target"
