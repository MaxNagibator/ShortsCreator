@echo off
cd /d "%~dp0"
dotnet run --project ShortsCreator\ShortsCreator.csproj --configuration Release
if errorlevel 1 pause
