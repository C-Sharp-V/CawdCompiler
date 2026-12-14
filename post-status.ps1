# Posts the result of the local run of coverage.bat as commit statuses on GitHub, where the branch protection of master
# requires them: Stryker is too slow to run in CI.
#
# coverage.bat calls this script with -Record Start and -Record End, to record the commit and the state of the working
# tree it tests, then without arguments to post the result. It posts nothing if the run did not test exactly the pushed
# HEAD commit. If the commit was not pushed yet, push it then run this script without arguments, rather than coverage.bat
# again.
param(
    [ValidateSet('', 'Start', 'End')]
    [string]$Record = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$TestProjectName = 'CawdCompiler.Test'
$StateFolder = Join-Path $PSScriptRoot 'CoverageReports'
$StartPath = Join-Path $StateFolder 'run-start.txt'
$EndPath = Join-Path $StateFolder 'run-end.txt'
$SummaryPath = Join-Path $StateFolder 'Summary.txt'
$ReportPath = Join-Path $PSScriptRoot "Test\$TestProjectName\reports\mutation-report.json"
$TestsContext = 'local/tests'
$StrykerContext = 'local/stryker'

function Get-Snapshot {
    $Head = git -C $PSScriptRoot rev-parse HEAD
    if ($LastExitCode -ne 0) { throw 'git rev-parse failed.' }

    # Untracked files count: the build picks them up, but the commit doesn't contain them.
    $Changes = @(git -C $PSScriptRoot status --porcelain --untracked-files=all)
    if ($LastExitCode -ne 0) { throw 'git status failed.' }

    return (@($Head) + $Changes) -join "`n"
}

function Read-Snapshot([string]$Path) {
    return (Get-Content -Raw -Encoding UTF8 $Path).TrimEnd()
}

function Save-Snapshot([string]$Path) {
    if (-not (Test-Path $StateFolder)) { New-Item -ItemType Directory $StateFolder | Out-Null }
    Set-Content -Path $Path -Value (Get-Snapshot) -Encoding UTF8
}

function Remove-IfExists([string]$Path) {
    if (Test-Path $Path) { Remove-Item $Path }
}

function Stop-WithError([string]$Message) {
    Write-Host "ERROR: $Message No status was posted."
    exit 1
}

function Get-Coverage([string]$Summary, [string]$Name) {
    $Match = [regex]::Match($Summary, "$Name coverage: (.+)")
    if (-not $Match.Success) { Stop-WithError "The $Name coverage is missing from $SummaryPath." }
    return $Match.Groups[1].Value.Trim()
}

function Publish-Status([string]$Sha, [string]$Context, [string]$State, [string]$Description) {
    # GitHub rejects a description longer than 140 characters.
    if ($Description.Length -gt 140) { $Description = $Description.Substring(0, 137) + '...' }

    gh api --method POST "repos/{owner}/{repo}/statuses/$Sha" -f "state=$State" -f "context=$Context" -f "description=$Description" --silent
    if ($LastExitCode -ne 0) { throw "Posting the $Context status failed." }

    Write-Host "Posted $Context = ${State}: $Description"
}

if ($Record -eq 'Start') {
    # Results of a previous run must not be taken for the results of this one, if this one fails before writing them.
    Remove-IfExists $EndPath
    Remove-IfExists $SummaryPath
    Remove-IfExists $ReportPath
    Save-Snapshot $StartPath
    exit 0
}

if ($Record -eq 'End') {
    Save-Snapshot $EndPath
    exit 0
}

if (-not (Test-Path $StartPath)) { Stop-WithError 'coverage.bat has not run.' }
if (-not (Test-Path $EndPath)) { Stop-WithError 'The last run of coverage.bat did not complete: the tests failed or it was interrupted.' }

$Start = Read-Snapshot $StartPath
$End = Read-Snapshot $EndPath
$Current = Get-Snapshot

if ($Start -ne $End) { Stop-WithError 'HEAD or the working tree changed while coverage.bat was running.' }
if ($Start -ne $Current) { Stop-WithError 'HEAD or the working tree changed since coverage.bat ran.' }

$SnapshotLines = @($Current -split "`n")
if ($SnapshotLines.Count -gt 1) { Stop-WithError 'coverage.bat ran with uncommitted or untracked changes.' }
$Head = $SnapshotLines[0]

if (-not (Test-Path $SummaryPath)) { Stop-WithError "$SummaryPath is missing." }
if (-not (Test-Path $ReportPath)) { Stop-WithError "$ReportPath is missing: Stryker did not complete." }

$Summary = Get-Content -Raw $SummaryPath
$LineCoverage = Get-Coverage $Summary 'Line'
$BranchCoverage = Get-Coverage $Summary 'Branch'

# The score is computed as Stryker does: errors and ignored mutants are not part of it.
$Count = @{}
foreach ($File in (Get-Content -Raw -Encoding UTF8 $ReportPath | ConvertFrom-Json).files.PSObject.Properties) {
    foreach ($Mutant in $File.Value.mutants) { $Count[$Mutant.status] = 1 + [int]$Count[$Mutant.status] }
}

$Killed = [int]$Count['Killed']
$Timeout = [int]$Count['Timeout']
$Survived = [int]$Count['Survived']
$NoCoverage = [int]$Count['NoCoverage']
$Detected = $Killed + $Timeout
$Total = $Detected + $Survived + $NoCoverage

if ($Total -eq 0) { Stop-WithError "$ReportPath contains no mutant." }

$Score = (100 * $Detected / $Total).ToString('F2', [Globalization.CultureInfo]::InvariantCulture)
$StrykerState = if ($Detected -eq $Total) { 'success' } else { 'failure' }
$StrykerDescription = "$Score% ($Killed killed, $Timeout timeout, $Survived survived, $NoCoverage no coverage)"
$TestsDescription = "Tests passed. Line coverage $LineCoverage, branch coverage $BranchCoverage."

git -C $PSScriptRoot fetch --quiet origin
if ($LastExitCode -ne 0) { throw 'git fetch failed.' }

$RemoteBranchList = @(git -C $PSScriptRoot branch -r --contains $Head)
if ($RemoteBranchList.Count -eq 0) { Stop-WithError "HEAD ($Head) is not pushed. Push the branch, then run: powershell -ExecutionPolicy Bypass -File post-status.ps1." }

Push-Location $PSScriptRoot
try {
    Publish-Status $Head $TestsContext 'success' $TestsDescription
    Publish-Status $Head $StrykerContext $StrykerState $StrykerDescription
}
finally {
    Pop-Location
}

if ($StrykerState -ne 'success') { exit 1 }
