@echo off
cd /d "%~dp0"
dotnet run --project Studio\Studio.csproj --configuration Release
if errorlevel 1 pause
