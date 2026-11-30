@echo off
cd /d "%~dp0"
dotnet run --project Timeline\Timeline.csproj --configuration Release
if errorlevel 1 pause
