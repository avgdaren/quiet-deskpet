@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0rebuild-and-start.ps1"
if errorlevel 1 pause
