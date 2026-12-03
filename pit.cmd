@echo off
rem Linha de comando do Pitstop. Comandos e opcoes: pit --help
if not exist "%~dp0app\pit.exe" (echo app\pit.exe nao encontrado. Rode build.cmd ^(desenvolvimento^) ou o instalador. & exit /b 1)
"%~dp0app\pit.exe" %*
