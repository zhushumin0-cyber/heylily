param(
    [string]$AppDirectory = $PSScriptRoot,
    [switch]$Mirror
)

$ErrorActionPreference = 'Stop'
$modelHost = if ($Mirror) { 'https://hf-mirror.com' } else { 'https://huggingface.co' }
$models = @(
    @{ Folder = 'VoiceModels'; Name = 'Qwen3.5-4B-Q4_K_M.gguf'; Repo = 'ggml-org/Qwen3.5-4B-GGUF'; Sha = '217002FA8008EF4FC6D548353A3AEBEF055A96E6FF8E0E2C0953EF8254A89C14' },
    @{ Folder = 'VoiceModels'; Name = 'qwen2.5-1.5b-instruct-q4_k_m.gguf'; Repo = 'Qwen/Qwen2.5-1.5B-Instruct-GGUF'; Sha = '6A1A2EB6D15622BF3C96857206351BA97E1AF16C30D7A74EE38970E434E9407E' },
    @{ Folder = 'VoiceModels'; Name = 'ggml-small-q5_1.bin'; Repo = 'ggerganov/whisper.cpp'; Sha = 'AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB' },
    @{ Folder = 'VisionModels'; Name = 'Qwen3VL-2B-Instruct-Q4_K_M.gguf'; Repo = 'Qwen/Qwen3-VL-2B-Instruct-GGUF'; Sha = '089D75C52F4B7FFC56BA998FFC50AAE89FCAFC755F9E7208AACCA281DCA6C2AE' },
    @{ Folder = 'VisionModels'; Name = 'mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf'; Repo = 'Qwen/Qwen3-VL-2B-Instruct-GGUF'; Sha = 'F9A68FABBA69C3B81E153367B2C7521030B0FA8BB0DE400C9599C8E6725F9C82' }
)

foreach ($model in $models) {
    $folder = Join-Path $AppDirectory $model.Folder
    $null = New-Item -ItemType Directory -Path $folder -Force
    $file = Join-Path $folder $model.Name
    if ((Test-Path -LiteralPath $file) -and (Get-FileHash -LiteralPath $file).Hash -eq $model.Sha) {
        Write-Output "Verified $($model.Name)"
        continue
    }
    $partial = $file + '.part'
    $url = "$modelHost/$($model.Repo)/resolve/main/$($model.Name)"
    Write-Output "Downloading $($model.Name)"
    & curl.exe --fail --location --retry 2 --connect-timeout 20 --speed-limit 1024 --speed-time 60 --continue-at - --output $partial $url
    if ($LASTEXITCODE -ne 0) { throw "Download failed for $($model.Name). Run this script again to resume." }
    if ((Get-FileHash -LiteralPath $partial).Hash -ne $model.Sha) {
        Remove-Item -LiteralPath $partial
        throw "Checksum failed for $($model.Name). Run this script again to retry."
    }
    Move-Item -LiteralPath $partial -Destination $file -Force
}
