@echo off
rem Packs the compiler as a dotnet tool package, used only as input to the C-Sharp-V.Verification package: the release variant in the nuget folder, and the debug variant in the nuget-debug folder.
rem Each variant is made of the top-level package and one package for each supported runtime identifier, and the previous ones are deleted first.
setlocal

set "PROJECT=%~dp0CawdCompiler\CawdCompiler.csproj"

call :Pack Release "%~dp0nuget"
if errorlevel 1 exit /b 1

call :Pack Debug "%~dp0nuget-debug"
if errorlevel 1 exit /b 1

exit /b 0

:Pack
if exist "%~2\*.nupkg" del /q "%~2\*.nupkg"
dotnet pack "%PROJECT%" -c %1 -p:Platform=x64 -o "%~2"
if errorlevel 1 (
    echo Packing the %1 variant failed.
    exit /b 1
)
exit /b 0
