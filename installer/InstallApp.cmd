@echo off
setlocal
set "VERSION=1.2.1"
set "COMMIT=7d353ce178cc5a9328a6e0afd16a3aaf9a809e38"
set "SDK=10.0.402"
set "WORK=%LOCALAPPDATA%\Sweetch\setup\win-%VERSION%"
set "APP=%LOCALAPPDATA%\Programs\Sweetch-Windows-%VERSION%"
if exist "%APP%\.sweetch-ready" if exist "%APP%\Sweetch.exe" goto ready
if not exist "%WORK%" mkdir "%WORK%" || goto failed

dotnet --list-sdks > "%WORK%\sdks.txt" 2>nul
findstr /b /c:"%SDK% " "%WORK%\sdks.txt" >nul
if not errorlevel 1 goto source
set "DOTNET_ROOT=%WORK%\dotnet"
if not exist "%DOTNET_ROOT%\sdk\%SDK%\dotnet.dll" (
  call :fetch "https://builds.dotnet.microsoft.com/dotnet/Sdk/%SDK%/dotnet-sdk-%SDK%-win-x64.zip" "%WORK%\sdk.zip" SHA512 ae4fd528cb7e9f6af6aaf7de36715a69f761f183744f1bb3025d19f5a92447090ec561410e46266c1d10a63781ed6f3de771760bc76c876d87daabc367b898cd || goto failed
  if not exist "%DOTNET_ROOT%" mkdir "%DOTNET_ROOT%" || goto failed
  tar.exe -xf "%WORK%\sdk.zip" -C "%DOTNET_ROOT%" || goto failed
)
set "PATH=%DOTNET_ROOT%;%PATH%"

:source
call :fetch "https://codeload.github.com/Ashalbe/sweetch-windows/zip/%COMMIT%" "%WORK%\source.zip" SHA256 b8abf0468fb6eb1b762fed8bd8fa2be5a4fb7003251c3ec48e0e5b79df81035c || goto failed
tar.exe -xf "%WORK%\source.zip" -C "%WORK%" || goto failed
call :fetch "https://github.com/jgm/pandoc/releases/download/3.12.1/pandoc-3.12.1-windows-x86_64.zip" "%WORK%\pandoc.zip" SHA256 6ef431cb20b2c24a0371fc19200dc49d452be54b1b5c9239f3462841ef53e587 || goto failed
tar.exe -xf "%WORK%\pandoc.zip" -C "%WORK%" || goto failed
set "SRC=%WORK%\sweetch-windows-%COMMIT%"
dotnet publish "%SRC%\src\Sweetch.App\Sweetch.App.csproj" -c Release -r win-x64 --self-contained "-p:PathMap=%SRC%=/_/" -o "%APP%" || goto failed
if not exist "%APP%\tools" mkdir "%APP%\tools" || goto failed
for %%F in (pandoc.exe COPYING.rtf COPYRIGHT.txt MANUAL.html) do (
  copy /y "%WORK%\pandoc-3.12.1\%%F" "%APP%\tools\" >nul || goto failed
)
for %%F in (LICENSE README.md THIRD-PARTY-NOTICES.md) do (
  copy /y "%SRC%\%%F" "%APP%\" >nul || goto failed
)
if not exist "%APP%\speech" mkdir "%APP%\speech" || goto failed
for %%F in (Install-Speech.cmd Install-Speech.ps1 server.py config.example.json requirements.lock.txt NAudio-LICENSE.txt) do (
  copy /y "%SRC%\tools\local-speech\%%F" "%APP%\speech\" >nul || goto failed
)
type nul > "%APP%\.sweetch-ready"

:ready
echo Sweetch installed in "%APP%".
echo For local dictation, run "%APP%\speech\Install-Speech.cmd".
exit /b 0

:fetch
if exist "%~2" (
  certutil.exe -hashfile "%~2" %~3 > "%WORK%\hash.txt"
  findstr /i /c:"%~4" "%WORK%\hash.txt" >nul
  if not errorlevel 1 exit /b 0
)
echo Downloading %~nx2 ...
curl.exe --fail --location --retry 3 --silent --show-error --output "%~2" "%~1" || exit /b 1
certutil.exe -hashfile "%~2" %~3 > "%WORK%\hash.txt"
findstr /i /c:"%~4" "%WORK%\hash.txt" >nul
if errorlevel 1 (
  echo Invalid checksum for %~nx2.
  exit /b 1
)
exit /b 0

:failed
echo Setup failed. Review the error above and rerun Install-Sweetch.cmd.
exit /b 1
