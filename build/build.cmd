@echo off
rem Compila o Backup Escola (gera dist\Servidor.exe e dist\Cliente.exe).
rem Uso: build\build.cmd            (com testes)
rem      build\build.cmd -SkipTests (sem testes)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
if errorlevel 1 (
  echo.
  echo A compilacao falhou.
  pause
  exit /b 1
)
pause
