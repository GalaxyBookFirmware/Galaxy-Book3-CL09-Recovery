@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "PSModulePath=%SystemRoot%\System32\WindowsPowerShell\v1.0\Modules"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "if ((Get-FileHash -LiteralPath '.\PanelRestore.exe' -Algorithm SHA256).Hash -ne '5D7DC6762DB6F2FAA5606EEDF8B747C8589D34F17DD5B10046BB8E852497F6B8'){exit 1}"
if errorlevel 1 goto bad
"%~dp0PanelRestore.exe" restore-0102
echo.
echo Save the complete Result folder. Do not repeat the restore or reboot automatically.
goto done
:bad
echo STOP - Launcher integrity check failed.
:done
popd
pause
