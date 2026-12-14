param(
    [string]$OutputDirectory = 'publish',
    [string]$PandocArchive
)

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    dotnet publish src/Sweetch.App/Sweetch.App.csproj -c Release -r win-x64 --self-contained "-p:PathMap=$PSScriptRoot=/_/" -o $OutputDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Сборка Sweetch завершилась с ошибкой.' }
    & ./scripts/bundle-pandoc.ps1 -Destination (Join-Path $OutputDirectory 'tools') -ArchivePath $PandocArchive
    Copy-Item LICENSE, THIRD-PARTY-NOTICES.md, README.md -Destination $OutputDirectory
    $speech = Join-Path $OutputDirectory 'speech'
    New-Item -ItemType Directory -Force -Path $speech | Out-Null
    foreach ($file in 'Install-Speech.cmd', 'Install-Speech.ps1', 'server.py', 'config.example.json', 'requirements.lock.txt', 'NAudio-LICENSE.txt') {
        Copy-Item -LiteralPath (Join-Path 'tools/local-speech' $file) -Destination $speech
    }
    Write-Output "Готово: $(Join-Path $OutputDirectory 'Sweetch.exe')"
}
finally { Pop-Location }
