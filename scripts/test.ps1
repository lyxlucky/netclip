<#
.SYNOPSIS
    NetClip layered test runner, Coverlet coverage aggregator, and quality gate script.
    Compatible with both Windows PowerShell 5.1 and PowerShell 7+ (pwsh).
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [ValidateSet('All', 'Fast', 'Unit', 'Integration', 'Security', 'Property', 'Snapshot', 'Ui', 'E2E', 'Architecture', 'Compliance', 'PlatformWindows', 'Robustness', 'Performance')]
    [string]$Category = 'All',

    [switch]$Coverage,

    [switch]$NoBuild,

    [switch]$SingleProc,

    [switch]$SkipE2E,

    [double]$MinLineCoverage = 0,

    [double]$MinBranchCoverage = 0,

    [double]$MinCoreCoverage = 0,

    [double]$MinInfrastructureCoverage = 0,

    [double]$MinPlatformWindowsCoverage = 0,

    [double]$MinAppCoverage = 0,

    [string]$SummaryOutputPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    $resultsRoot = Join-Path $repoRoot 'TestResults'
    $coverageRoot = Join-Path $repoRoot 'coverage'

    if ($Coverage) {
        # Clear stale coverage files so ReportGenerator only merges current run results
        Get-ChildItem -Path (Join-Path $repoRoot 'tests') -Directory -Filter 'TestResults' -Recurse -ErrorAction SilentlyContinue |
            Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
        if (Test-Path $resultsRoot) { Remove-Item -Recurse -Force $resultsRoot }
        if (Test-Path $coverageRoot) { Remove-Item -Recurse -Force $coverageRoot }
        New-Item -ItemType Directory -Force -Path $resultsRoot | Out-Null
    }

    if (-not $NoBuild) {
        Write-Host "==> Building NetClip.sln ($Configuration, WarningsAsErrors=true)..." -ForegroundColor Cyan
        $buildArgs = @('build', 'NetClip.sln', '--configuration', $Configuration, '--no-restore', '-p:TreatWarningsAsErrors=true')
        if ($SingleProc) {
            $buildArgs += @('-m:1', '/nodeReuse:false')
        }
        & dotnet @buildArgs
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }

    $coreTestsProject = 'tests/NetClip.Tests/NetClip.Tests.csproj'
    $uiTestsProject = 'tests/NetClip.Tests.Ui/NetClip.Tests.Ui.csproj'
    $archTestsProject = 'tests/NetClip.Tests.Architecture/NetClip.Tests.Architecture.csproj'
    $inProcessProjects = @(
        $coreTestsProject,
        $uiTestsProject,
        $archTestsProject
    )
    $e2eProject = 'tests/NetClip.Tests.E2E/NetClip.Tests.E2E.csproj'
    $e2eDiagDir = Join-Path $resultsRoot 'e2e-diagnostics'

    function Clear-StaleE2EDiagnostic {
        if (Test-Path $e2eDiagDir) {
            Remove-Item -Recurse -Force $e2eDiagDir -ErrorAction SilentlyContinue
        }
    }

    function Invoke-DotnetTestRun {
        param(
            [string]$TargetPath,
            [string]$FilterExpr,
            [bool]$CollectCoverage
        )

        $argsList = @(
            'test', $TargetPath,
            '--configuration', $Configuration,
            '--no-build',
            '--verbosity', 'normal',
            '--results-directory', $resultsRoot,
            '--logger', 'trx'
        )

        if (-not [string]::IsNullOrWhiteSpace($FilterExpr)) {
            $argsList += @('--filter', $FilterExpr)
        }

        if ($CollectCoverage) {
            $argsList += @(
                '--settings', (Join-Path $repoRoot 'coverlet.runsettings'),
                '--collect:XPlat Code Coverage'
            )
        }

        Write-Host "==> Running tests: dotnet $($argsList -join ' ')" -ForegroundColor Cyan
        $prevCovEnv = $env:NETCLIP_COVERAGE_RUN
        try {
            if ($CollectCoverage) {
                $env:NETCLIP_COVERAGE_RUN = '1'
            }
            else {
                Remove-Item Env:NETCLIP_COVERAGE_RUN -ErrorAction SilentlyContinue
            }

            & dotnet @argsList
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        }
        finally {
            if ($null -eq $prevCovEnv) {
                Remove-Item Env:NETCLIP_COVERAGE_RUN -ErrorAction SilentlyContinue
            }
            else {
                $env:NETCLIP_COVERAGE_RUN = $prevCovEnv
            }
        }
    }

    switch ($Category) {
        'All' {
            # Phase 1: In-process unit, integration, headless UI, and architecture suites (with optional Coverlet)
            foreach ($proj in $inProcessProjects) {
                Invoke-DotnetTestRun -TargetPath $proj -FilterExpr '' -CollectCoverage:$Coverage.IsPresent
            }

            # Phase 2: Real Windows desktop FlaUI E2E suite (runs sequentially after in-process suites to avoid CPU/focus contention)
            if (-not $SkipE2E) {
                Clear-StaleE2EDiagnostic
                Invoke-DotnetTestRun -TargetPath $e2eProject -FilterExpr '' -CollectCoverage:$false
            }
        }
        'Fast' {
            # Pure in-memory Unit tests + Architecture guardrails only (skip UI/E2E discovery completely)
            Invoke-DotnetTestRun -TargetPath $coreTestsProject -FilterExpr 'Category=Unit' -CollectCoverage:$Coverage.IsPresent
            Invoke-DotnetTestRun -TargetPath $archTestsProject -FilterExpr '' -CollectCoverage:$Coverage.IsPresent
        }
        'Ui' {
            Invoke-DotnetTestRun -TargetPath $uiTestsProject -FilterExpr '' -CollectCoverage:$Coverage.IsPresent
        }
        'E2E' {
            Clear-StaleE2EDiagnostic
            Invoke-DotnetTestRun -TargetPath $e2eProject -FilterExpr '' -CollectCoverage:$false
        }
        'Architecture' {
            Invoke-DotnetTestRun -TargetPath $archTestsProject -FilterExpr '' -CollectCoverage:$Coverage.IsPresent
        }
        'Compliance' {
            Invoke-DotnetTestRun -TargetPath $archTestsProject -FilterExpr 'Category=Compliance' -CollectCoverage:$Coverage.IsPresent
        }
        'Security' {
            Invoke-DotnetTestRun -TargetPath $coreTestsProject -FilterExpr 'Category=Security' -CollectCoverage:$Coverage.IsPresent
            Invoke-DotnetTestRun -TargetPath $archTestsProject -FilterExpr 'Category=Security' -CollectCoverage:$Coverage.IsPresent
        }
        'Robustness' {
            Invoke-DotnetTestRun -TargetPath $coreTestsProject -FilterExpr 'Category=Robustness' -CollectCoverage:$Coverage.IsPresent
            Invoke-DotnetTestRun -TargetPath $uiTestsProject -FilterExpr 'Category=Robustness' -CollectCoverage:$Coverage.IsPresent
        }
        'Performance' {
            Invoke-DotnetTestRun -TargetPath $coreTestsProject -FilterExpr 'Category=Performance' -CollectCoverage:$Coverage.IsPresent
            Invoke-DotnetTestRun -TargetPath $uiTestsProject -FilterExpr 'Category=Performance' -CollectCoverage:$Coverage.IsPresent
        }
        default {
            # Unit, Integration, Property, Snapshot, PlatformWindows reside in NetClip.Tests
            Invoke-DotnetTestRun -TargetPath $coreTestsProject -FilterExpr "Category=$Category" -CollectCoverage:$Coverage.IsPresent
        }
    }

    if (-not $Coverage) {
        Write-Host "==> Tests completed successfully." -ForegroundColor Green
        exit 0
    }

    $allCobertura = @(Get-ChildItem -Path $resultsRoot -Filter 'coverage.cobertura.xml' -Recurse -File)
    $coberturaFiles = @($allCobertura | Where-Object { $_.FullName -notmatch '[\\/]In[\\/]' })
    if ($coberturaFiles.Count -eq 0) {
        $coberturaFiles = $allCobertura
    }
    if ($coberturaFiles.Count -eq 0) {
        Write-Error "No coverage.cobertura.xml files were produced under $resultsRoot."
        exit 1
    }

    $reportDir = Join-Path $coverageRoot 'report'
    $reportsArg = ($coberturaFiles | ForEach-Object { $_.FullName }) -join ';'
    Write-Host "==> Aggregating $($coberturaFiles.Count) coverage file(s) with ReportGenerator..." -ForegroundColor Cyan

    & dotnet tool run reportgenerator `
        "-reports:$reportsArg" `
        "-targetdir:$reportDir" `
        "-reporttypes:HtmlInline_AzurePipelines;MarkdownSummaryGithub;XmlSummary;Cobertura" `
        "-title:NetClip Coverage Report"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $summaryXmlPath = Join-Path $reportDir 'Summary.xml'
    if (-not (Test-Path $summaryXmlPath)) {
        Write-Error "ReportGenerator did not emit $summaryXmlPath."
        exit 1
    }

    [xml]$summaryXml = Get-Content -Path $summaryXmlPath -Raw
    $summaryNode = $summaryXml.CoverageReport.Summary
    $overallLine = [double]$summaryNode.Linecoverage
    $overallBranch = [double]$summaryNode.Branchcoverage

    Write-Host ""
    Write-Host "================ NetClip Coverage Summary ================" -ForegroundColor Green
    Write-Host ("Overall Line Coverage:   {0:F2}% ({1}/{2})" -f $overallLine, $summaryNode.Coveredlines, $summaryNode.Coverablelines)
    Write-Host ("Overall Branch Coverage: {0:F2}% ({1}/{2})" -f $overallBranch, $summaryNode.Coveredbranches, $summaryNode.Totalbranches)
    Write-Host "----------------------------------------------------------"

    $coreLine = 0.0
    $infraLine = 0.0
    $platformWindowsLine = 0.0
    $appLine = 0.0
    $assemblies = @($summaryXml.CoverageReport.Coverage.Assembly)
    foreach ($asm in $assemblies) {
        $name = [string]$asm.name
        $linePct = [double]$asm.coverage
        $branchPct = if ($asm.branchcoverage -and $asm.branchcoverage -ne 'NaN') { [double]$asm.branchcoverage } else { 0.0 }
        Write-Host ("  {0,-28} Line: {1,6:F2}%   Branch: {2,6:F2}%" -f $name, $linePct, $branchPct)
        switch ($name) {
            'NetClip.Core'             { $coreLine = $linePct }
            'NetClip.Infrastructure'   { $infraLine = $linePct }
            'NetClip.Platform.Windows' { $platformWindowsLine = $linePct }
            'NetClip'                  { $appLine = $linePct }
        }
    }
    Write-Host "==========================================================" -ForegroundColor Green
    Write-Host "HTML report: $(Join-Path $reportDir 'index.html')"

    $markdownPath = Join-Path $reportDir 'SummaryGithub.md'
    if (-not [string]::IsNullOrWhiteSpace($SummaryOutputPath) -and (Test-Path $markdownPath)) {
        Get-Content -Path $markdownPath -Raw | Out-File -FilePath $SummaryOutputPath -Append -Encoding utf8
    }

    $gateFailed = $false
    if ($MinLineCoverage -gt 0 -and $overallLine -lt $MinLineCoverage) {
        Write-Host "::error::Overall line coverage ($overallLine%) is below threshold ($MinLineCoverage%)." -ForegroundColor Red
        $gateFailed = $true
    }
    if ($MinBranchCoverage -gt 0 -and $overallBranch -lt $MinBranchCoverage) {
        Write-Host "::error::Overall branch coverage ($overallBranch%) is below threshold ($MinBranchCoverage%)." -ForegroundColor Red
        $gateFailed = $true
    }
    if ($MinCoreCoverage -gt 0 -and $coreLine -lt $MinCoreCoverage) {
        Write-Host "::error::NetClip.Core line coverage ($coreLine%) is below threshold ($MinCoreCoverage%)." -ForegroundColor Red
        $gateFailed = $true
    }
    if ($MinInfrastructureCoverage -gt 0 -and $infraLine -lt $MinInfrastructureCoverage) {
        Write-Host "::error::NetClip.Infrastructure line coverage ($infraLine%) is below threshold ($MinInfrastructureCoverage%)." -ForegroundColor Red
        $gateFailed = $true
    }
    if ($MinPlatformWindowsCoverage -gt 0 -and $platformWindowsLine -lt $MinPlatformWindowsCoverage) {
        Write-Host "::error::NetClip.Platform.Windows line coverage ($platformWindowsLine%) is below threshold ($MinPlatformWindowsCoverage%)." -ForegroundColor Red
        $gateFailed = $true
    }
    if ($MinAppCoverage -gt 0 -and $appLine -lt $MinAppCoverage) {
        Write-Host "::error::NetClip (App) line coverage ($appLine%) is below threshold ($MinAppCoverage%)." -ForegroundColor Red
        $gateFailed = $true
    }

    if ($gateFailed) {
        exit 1
    }
}
finally {
    Pop-Location
}
