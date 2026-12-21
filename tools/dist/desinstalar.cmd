@echo off
rem Remocao do SolidEdgeMcp para o usuario atual, sem administrador. Feche o Solid Edge antes.
if not exist "%~dp0instalar.ps1" (
  echo Falta o instalar.ps1. Extraia o ZIP inteiro antes de rodar.
  pause
  exit /b 1
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0instalar.ps1" -Remover
set RC=%ERRORLEVEL%
echo.
pause
exit /b %RC%
