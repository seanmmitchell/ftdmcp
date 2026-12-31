@echo off
setlocal
if exist "%~dp0ftdmcp.exe" (
  "%~dp0ftdmcp.exe" install
) else (
  "%~dp0artifacts\0.8.0-rc1\ftdmcp.exe" install
)
set "result=%errorlevel%"
pause
exit /b %result%
