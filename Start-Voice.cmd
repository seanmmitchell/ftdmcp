@echo off
setlocal
set "app=%~dp0ftdmcp.exe"
if not exist "%app%" if exist "%~dp0artifacts\0.7.0-rc4\ftdmcp.exe" set "app=%~dp0artifacts\0.7.0-rc4\ftdmcp.exe"
if not exist "%app%" set "app=%~dp0artifacts\win-x64\ftdmcp.exe"
if not exist "%app%" (
  echo Could not find ftdmcp.exe. Extract the entire release or publish the host.
  pause
  exit /b 1
)
title FtD MCP - Hold F8 to speak
"%app%" --voice --speak
if errorlevel 1 pause
