param([string]$OutputPath = (Join-Path $PSScriptRoot '../artifacts/Sweetch-Setup.exe'))

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$icon = Join-Path $PSScriptRoot '../src/Sweetch.App/Assets/Sweetch.ico'
$script = Join-Path $PSScriptRoot 'InstallApp.cmd'
$source = Join-Path $PSScriptRoot 'Setup.cs'
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutputPath) | Out-Null
& $compiler /nologo /target:winexe /optimize+ /codepage:65001 "/out:$OutputPath" "/win32icon:$icon" "/resource:$script,InstallApp.cmd" $source
if ($LASTEXITCODE -ne 0) { throw 'Sweetch installer build failed.' }
Write-Output $OutputPath
