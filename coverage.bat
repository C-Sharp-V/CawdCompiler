@echo off
rem Usage: coverage.bat [upload]
rem With upload, the mutation report is sent to the Stryker dashboard, where it replaces the report of master.

setlocal

call "%~dp0..\..\Certification\set_tokens.bat"

set PROJECTNAME=CawdCompiler
set TESTPROJECTNAME=%PROJECTNAME%.Test
set PLATFORM=x64
set CONFIGURATION=Debug
set FRAMEWORK=net10.0
set RESULTFILENAME=Coverage-%PROJECTNAME%.xml
set RESULTFILEPATH="%~dp0Test\%TESTPROJECTNAME%\bin\%PLATFORM%\%CONFIGURATION%\%FRAMEWORK%\%RESULTFILENAME%"

set REPORTGENERATOR_VERSION=5.4.1
set REPORTGENERATOR=ReportGenerator.%REPORTGENERATOR_VERSION%
set REPORTGENERATOR_EXE=".\packages\%REPORTGENERATOR%\tools\net8.0\ReportGenerator.exe"

set REPORTPATH=.\Test\%TESTPROJECTNAME%\reports\mutation-report.json
set UPLOADPATH=%TEMP%\mutation-report-%PROJECTNAME%.json

if /i "%~1"=="upload" if not defined CSHARPV_CAWDCOMPILER_STRYKER_TOKEN goto error_no_token

rem The result is meant for the commit of a pull request, and nothing is pushed to master directly.
set BRANCHNAME=
for /f "delims=" %%i in ('git branch --show-current') do set BRANCHNAME=%%i
if not "%BRANCHNAME%"=="master" goto branch_checked
echo WARNING: The current branch is master. Press Ctrl+C to cancel, or any other key to continue.
pause >nul
:branch_checked

rem The result is posted as statuses of the HEAD commit, so it must come from a run on a clean working tree.
for /f "delims=" %%i in ('git status --porcelain') do goto error_dirty_tree

rem Records the commit and working tree tested, to check before posting that they have not changed.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0post-status.ps1" -Record Start

nuget install ReportGenerator -Version %REPORTGENERATOR_VERSION% -OutputDirectory packages
dotnet tool install -g dotnet-stryker --version 4.16.0

if not exist %REPORTGENERATOR_EXE% goto error_package_not_found

if exist ".\Test\%TESTPROJECTNAME%\publish" rd /S /Q ".\Test\%TESTPROJECTNAME%\publish"

dotnet build ./Test/%TESTPROJECTNAME% /p:Platform=%PLATFORM% -c %CONFIGURATION% -f %FRAMEWORK%

if exist .\Test\%TESTPROJECTNAME%\*.log del .\Test\%TESTPROJECTNAME%\*.log
if exist %RESULTFILEPATH% del %RESULTFILEPATH%

dotnet test --output Detailed --coverage --coverage-output-format cobertura --coverage-output %RESULTFILEPATH%
if errorlevel 1 goto error_tests_failed

%REPORTGENERATOR_EXE% -reports:%RESULTFILEPATH% -targetdir:.\CoverageReports -reporttypes:Html;TextSummary "-assemblyfilters:+%PROJECTNAME%" "-filefilters:-*.g.cs;-*\C-Sharp-V.StrykerTools\*"

dotnet stryker --project "%PROJECTNAME%.csproj" --test-project ".\Test\%TESTPROJECTNAME%\%TESTPROJECTNAME%.csproj" --config-file ".\Test\%TESTPROJECTNAME%\stryker-config.json" --configuration:%CONFIGURATION% --reporter progress --reporter html --reporter json --output ".\Test\%TESTPROJECTNAME%"
if exist .\Test\%TESTPROJECTNAME%\.gitignore del .\Test\%TESTPROJECTNAME%\.gitignore
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0post-status.ps1" -Record End

echo.
echo Coverage:
if exist .\CoverageReports\Summary.txt findstr /C:"coverage: " .\CoverageReports\Summary.txt
echo Mutation Score:
rem The score is printed once all runs are over, since the output of the runs is too long to find them. Errors and ignored mutants are not part of the score.
powershell -NoProfile -Command "foreach ($Name in @('\')) { $Path = '.\Test\%TESTPROJECTNAME%' + $Name + 'reports\mutation-report.json'; if (-not (Test-Path $Path)) { Write-Host ('  %PROJECTNAME%: no mutation report'); continue }; $Count = @{}; foreach ($File in (Get-Content -Raw $Path | ConvertFrom-Json).files.PSObject.Properties) { foreach ($Mutant in $File.Value.mutants) { $Count[$Mutant.status] = 1 + $Count[$Mutant.status] } }; $Detected = [int]$Count['Killed'] + [int]$Count['Timeout']; $Total = $Detected + [int]$Count['Survived'] + [int]$Count['NoCoverage']; $Score = if ($Total -gt 0) { (100 * $Detected / $Total).ToString('F2') + '%%' } else { 'n/a' }; Write-Host ('  {0}: {1} ({2} killed, {3} timeout, {4} survived, {5} no coverage)' -f $Score, '%PROJECTNAME%', [int]$Count['Killed'], [int]$Count['Timeout'], [int]$Count['Survived'], [int]$Count['NoCoverage']) }"

echo.
echo Commit Statuses:
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0post-status.ps1"

if /i not "%~1"=="upload" goto end

echo.
echo Upload to the Stryker dashboard:
if exist "%UPLOADPATH%" del "%UPLOADPATH%"
rem The dashboard refuses a report over 100 MB. The lists of covering tests are most of its size, so they are emptied in the uploaded copy, which is outside the working tree to keep it clean.
powershell -NoProfile -Command "$Text = [IO.File]::ReadAllText((Resolve-Path '%REPORTPATH%')); $Pattern = '\x22coveredBy\x22:\s*\[(?:[^\x22\]]|\x22(?:[^\x22\\]|\\.)*\x22)*\]'; $Text = [regex]::Replace($Text, $Pattern, ([char]34 + 'coveredBy' + [char]34 + ':[]')); [IO.File]::WriteAllText($env:UPLOADPATH, $Text)"
if not exist "%UPLOADPATH%" goto error_upload_failed

curl.exe --fail-with-body -X PUT -H "Content-Type: application/json" -H "X-Api-Key: %CSHARPV_CAWDCOMPILER_STRYKER_TOKEN%" --data-binary "@%UPLOADPATH%" https://dashboard.stryker-mutator.io/api/reports/github.com/C-Sharp-V/%PROJECTNAME%/master
if errorlevel 1 goto error_upload_failed

echo.
del "%UPLOADPATH%"

goto end

:error_no_token
echo ERROR: CSHARPV_CAWDCOMPILER_STRYKER_TOKEN is not set.
goto end

:error_upload_failed
echo.
echo ERROR: The mutation report was not uploaded.
goto end

:error_dirty_tree
echo ERROR: The working tree has uncommitted or untracked changes. Commit them first.
git status --short
goto end

:error_package_not_found
echo ERROR: ReportGenerator not found.
goto end

:error_tests_failed
echo ERROR: Tests failed.
goto end

:end
if exist *.log del *.log
if exist *Result*.xml del *Result*.xml
