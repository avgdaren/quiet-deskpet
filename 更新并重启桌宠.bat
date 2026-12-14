@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0rebuild-and-start.ps1" -ForceRebuild
if errorlevel 1 pause
