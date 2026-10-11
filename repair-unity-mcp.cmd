@echo off
rem repair-unity-mcp.cmd - reapply the version-agnostic auth patch for Unity MCP.
rem Run once after the dsh-unity-mcp plugin is updated or reinstalled.
rem Usage: repair-unity-mcp.cmd [--check] [--no-pause]
rem
rem NOTE: keep this file pure ASCII. cmd.exe parses .cmd files using the system
rem ANSI codepage, so non-ASCII comments can corrupt the script on non-UTF8 hosts.
setlocal
chcp 65001 >nul

set "NODE_EXE="
where node >nul 2>nul && set "NODE_EXE=node"

if not defined NODE_EXE (
  if exist "%USERPROFILE%\.dsh\tools\bin\node.exe" set "NODE_EXE=%USERPROFILE%\.dsh\tools\bin\node.exe"
)

if not defined NODE_EXE (
  echo [ERROR] node.exe not found.
  echo         Install Node.js, or make sure "%USERPROFILE%\.dsh\tools\bin\node.exe" exists.
  goto :hold
)

"%NODE_EXE%" "%~dp0repair-unity-mcp.mjs" %*
set "RC=%ERRORLEVEL%"

:hold
rem Any argument containing --no-pause suppresses the blocking prompt.
echo %* | find /i "--no-pause" >nul && exit /b %RC%
echo.
pause
exit /b %RC%
