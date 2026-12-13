@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Reset-MailDigitalEmployee.ps1"
endlocal
