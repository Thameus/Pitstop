@echo off
rem Linha de comando do Pitstop: pit status [--json] | pit up/start/restart <perfil> | pit down/stop <perfil>|--todos | pit build/sync/logs/remover <perfil> | pit projetos | pit ui | pit ajustes | pit --help
if not exist "%~dp0app\pit.exe" (echo app\pit.exe nao encontrado. Rode build.cmd ^(desenvolvimento^) ou o instalador. & exit /b 1)
"%~dp0app\pit.exe" %*
