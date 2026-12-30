@echo off
rem Wrapper so the helper can be started from cmd.exe or by double-click.
rem Example: tools\EBikeStudio\build.cmd all
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
