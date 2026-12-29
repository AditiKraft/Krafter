@echo off
setlocal
rem Run from the template repository, even when launched from Explorer.
pushd "%~dp0.." || exit /b 1
set "project=AditiKraft.Krafter.Templates.csproj"
if not exist "%project%" goto failed

echo Packing Krafter templates...
dotnet pack "%project%" -c Release -o nupkg
if errorlevel 1 goto failed

rem Install only this build, even if nupkg contains other releases.
set "version="
for /f "delims=" %%v in ('dotnet msbuild "%project%" -nologo -getProperty:PackageVersion') do set "version=%%v"
if not defined version goto failed
set "package=nupkg\AditiKraft.Krafter.Templates.%version%.nupkg"
if not exist "%package%" goto failed

rem Reinstalling the same version requires removing the old registration first.
dotnet new uninstall AditiKraft.Krafter.Templates 2>nul
rem The .NET 10 CLI returns 103 when the package is not installed yet.
if errorlevel 1 if not "%errorlevel%"=="103" goto failed
dotnet new install "%package%"
if errorlevel 1 goto failed

echo.
echo Create a project with either command
echo   dotnet new krafter -n YourProjectName
echo   dotnet new krafter-single -n YourProjectName
popd
pause
exit /b 0

:failed
echo Failed to pack or install the Krafter templates.
popd
pause
exit /b 1
