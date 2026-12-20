@echo off
rem Double-click to start Space Engineers 2 (Steam) with Subspace Drive from this folder.
rem A plugin is unsigned code with full access to your PC: only run it if you trust the source.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0launch.ps1"
if errorlevel 1 pause
