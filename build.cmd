@echo off
rem Compila o SolidEdgeMcp.exe com o csc que ja vem no Windows (.NET Framework 4.x) - sem Visual Studio.
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo [ERRO] csc.exe nao encontrado em %CSC%
  exit /b 1
)
if not exist bin mkdir bin
"%CSC%" /nologo /platform:x64 /target:exe /optimize+ /out:bin\SolidEdgeMcp.exe /r:System.Web.Extensions.dll /r:System.Core.dll /r:System.IO.Compression.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /resource:recursos\skills.zip,skills.zip /recurse:src\*.cs
if errorlevel 1 (
  echo [ERRO] compilacao falhou
  exit /b 1
)
echo OK: bin\SolidEdgeMcp.exe
