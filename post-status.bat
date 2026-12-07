@echo off
rem Posts the result of the last run of coverage.bat as statuses of the pushed HEAD commit. See post-status.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0post-status.ps1"
