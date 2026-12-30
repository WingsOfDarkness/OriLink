@echo off
setlocal
echo OriLink - Hollow Knight co-op
echo Close both games before installing. First installation can take several minutes.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1"
if errorlevel 1 (
    echo Installation stopped. See README.txt for help.
    pause
    exit /b 1
)
echo Open OriHallownest-0.9.25\Game\Play.exe to play.
pause
exit /b 0
