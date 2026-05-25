@echo off
cd /d "%~dp0.."
python -m ptools.command_bridge_server
pause
