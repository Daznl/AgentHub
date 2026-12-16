@echo off
rem Runs Share-Learning.ps1 where the execution policy blocks PowerShell scripts. Same switch: -WhatIf.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Share-Learning.ps1" %*
