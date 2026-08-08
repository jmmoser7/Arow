@echo off
rem Run an OpenFOAM command inside the blueCFD environment against the live test case.
rem Usage: foam.bat <case dir> <command ...>
setlocal
set "CASE=%~1"
shift
call "C:\Program Files\blueCFD-Core-2024\setvars_OF12.bat" >nul 2>&1
cd /d "%CASE%"
set "ARGS="
:loop
if "%~1"=="" goto run
set "ARGS=%ARGS% %1"
shift
goto loop
:run
%ARGS%
