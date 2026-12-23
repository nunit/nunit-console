@echo off
rem Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt
dotnet "%~dp0..\nunit-netcore-console.dll" %*
exit /b %errorlevel%
