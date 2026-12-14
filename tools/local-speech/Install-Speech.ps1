param([switch]$Cuda)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Join-Path $env:LOCALAPPDATA 'Sweetch/speech'
$venv = Join-Path $root '.venv'
$model = Join-Path $root 'models/large-v3'
$setup = Join-Path $root '.setup'
$configPath = Join-Path $root 'config.json'
$serverPath = Join-Path $root 'server.py'
$pythonVersion = '3.12.14'

function Get-VerifiedFile($Url, $Path, $Sha256) {
    if ((Test-Path -LiteralPath $Path) -and (Get-FileHash -LiteralPath $Path).Hash -eq $Sha256) { return }
    $partial = "$Path.download"
    Write-Host "Downloading $(Split-Path -Leaf $Path)..."
    & curl.exe --fail --location --retry 3 --continue-at - --output $partial $Url
    if ($LASTEXITCODE -ne 0) { throw "Download failed. Run the installer again to retry: $Url" }
    if ((Get-FileHash -LiteralPath $partial).Hash -ne $Sha256) {
        Remove-Item -LiteralPath $partial
        throw "The checksum did not match for $Url. Run the installer again to download a fresh copy."
    }
    Move-Item -LiteralPath $partial -Destination $Path -Force
}

$python = Join-Path $venv 'Scripts/python.exe'
if ((Test-Path -LiteralPath $serverPath) -and (Test-Path -LiteralPath $configPath) -and
    (Test-Path -LiteralPath $python) -and (Test-Path -LiteralPath (Join-Path $model 'model.bin'))) {
    Write-Host 'Sweetch speech is already installed. Open Sweetch and use Ctrl+Shift+Space.'
    exit 0
}

New-Item -ItemType Directory -Force -Path $setup, $model | Out-Null
$uvVersion = '0.12.5'
$uvArchive = Join-Path $setup 'uv-x86_64-pc-windows-msvc.zip'
$uvUrl = "https://github.com/astral-sh/uv/releases/download/$uvVersion/uv-x86_64-pc-windows-msvc.zip"
Get-VerifiedFile $uvUrl $uvArchive '4c4d49d8738847d9b71ba319e49a5688c93eac0fe6204b1df24e98528dddf39a'
Expand-Archive -LiteralPath $uvArchive -DestinationPath $setup -Force
$uv = (Get-ChildItem -LiteralPath $setup -Filter 'uv.exe' -File -Recurse | Select-Object -First 1).FullName
if (-not $uv) { throw 'uv.exe was not found in the verified archive.' }

if (-not (Test-Path -LiteralPath $python)) {
    & $uv --no-config venv --managed-python --python $pythonVersion $venv
    if ($LASTEXITCODE -ne 0) { throw 'Could not create the speech Python environment.' }
}
$requirements = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'requirements.lock.txt')
if (-not $Cuda) { $requirements = $requirements | Where-Object { $_ -notmatch '^nvidia-' } }
$selected = Join-Path $setup 'requirements.txt'
$requirements | Set-Content -LiteralPath $selected -Encoding Ascii
& $uv --no-config pip sync --python $python --only-binary :all: $selected
if ($LASTEXITCODE -ne 0) { throw 'Could not install the speech packages.' }

$revision = 'edaa852ec7e145841d8ffdb056a99866b5f0a478'
$modelsUrl = "https://huggingface.co/Systran/faster-whisper-large-v3/resolve/$revision"
$files = [ordered]@{
    'config.json'              = 'a9306624f5ec14270a014b647e5c316b6e03a662c369758d1b90697a7b0655b9'
    'preprocessor_config.json' = '7ccc62c6f2765af1f3b46c00c9b5894426835a05021c8b9c01eecb6dfb542711'
    'tokenizer.json'           = '6d8cbd7cd0d8d5815e478dac67b85a26bbe77c1f5e0c6d76d1ce2abc0e5f21ca'
    'vocabulary.json'          = 'c69260f2ab26d659b7c398f9a2b2b48ed0df16c3b47d7326782fd9cba71690c1'
    'model.bin'                = '69f74147e3334731bc3a76048724833325d2ec74642fb52620eda87352e3d4f1'
}
foreach ($file in $files.Keys) {
    Get-VerifiedFile "$modelsUrl/$file" (Join-Path $model $file) $files[$file]
}

$config = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'config.example.json') -Raw | ConvertFrom-Json
if (-not $Cuda) {
    $config.device = 'cpu'
    $config.compute_type = 'int8'
}
$config | ConvertTo-Json | Set-Content -LiteralPath $configPath -Encoding Ascii
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'server.py') -Destination $serverPath
Write-Host 'Sweetch speech is ready. Open Sweetch and use Ctrl+Shift+Space to start or finish dictation.'
