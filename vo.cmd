@echo off
rem The one command: vo start, vo test, vo --help. Needs the .NET SDK of global.json and Docker for PostgreSQL.
setlocal
set DN=dotnet
if defined DOTNET set DN=%DOTNET%
if exist "%~dp0pgsql\bin" set ONLINE_PGBIN=%~dp0pgsql\bin
"%DN%" build "%~dp0Online.slnx" -c Release -v q --nologo -m:2 -tl:off -clp:ErrorsOnly;NoSummary || exit /b 1
"%DN%" "%~dp0src\Vo\bin\Release\net10.0\vo.dll" %*
