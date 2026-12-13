<#
.SYNOPSIS
    NetClip unified code compliance and static quality gate runner.
    Compatible with both Windows PowerShell 5.1 and PowerShell 7+ (pwsh).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts/lint.ps1 -Mode All -Configuration Release
    powershell -ExecutionPolicy Bypass -File scripts/lint.ps1 -Mode Format -Fix
    powershell -ExecutionPolicy Bypass -File scripts/lint.ps1 -Mode Scripts
#>
[CmdletBinding()]
param(
    [ValidateSet('All', 'Format', 'Analyzers', 'Architecture', 'Scripts', 'Audit')]
    [string]$Mode = 'All',

    [switch]$Fix,

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$NoRestore,

    [switch]$SingleProc
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    $solutionPath = Join-Path $repoRoot 'NetClip.sln'
    $scriptsDir = Join-Path $repoRoot 'scripts'
    $psaSettingsPath = Join-Path $scriptsDir 'PSScriptAnalyzerSettings.psd1'

    function Invoke-AuditGate {
        param([bool]$SkipRestore)

        if (-not $SkipRestore) {
            Write-Host '==> [Audit] Restoring NetClip.sln with NuGetAudit enforcement (NU1902/NU1903/NU1904 as errors)...' -ForegroundColor Cyan
            & dotnet restore $solutionPath
            if ($LASTEXITCODE -ne 0) {
                exit $LASTEXITCODE
            }
        }

        Write-Host '==> [Audit] Checking vulnerable NuGet packages (direct & transitive)...' -ForegroundColor Cyan
        $jsonLines = & dotnet list $solutionPath package --vulnerable --include-transitive --format json
        if ($LASTEXITCODE -ne 0) {
            Write-Host '::error::dotnet list package --vulnerable failed.' -ForegroundColor Red
            exit $LASTEXITCODE
        }

        $jsonRaw = ($jsonLines -join "`n").Trim()
        if ([string]::IsNullOrWhiteSpace($jsonRaw)) {
            Write-Host '::error::dotnet list package --vulnerable produced empty JSON output.' -ForegroundColor Red
            exit 1
        }

        $report = $jsonRaw | ConvertFrom-Json
        $findings = New-Object System.Collections.Generic.List[string]

        if ($null -ne $report -and $report.PSObject.Properties['projects'] -and $null -ne $report.projects) {
            foreach ($project in @($report.projects)) {
                if ($null -eq $project -or -not $project.PSObject.Properties['frameworks'] -or $null -eq $project.frameworks) {
                    continue
                }

                foreach ($fw in @($project.frameworks)) {
                    $pkgLists = @()
                    if ($fw.PSObject.Properties['topLevelPackages'] -and $null -ne $fw.topLevelPackages) {
                        $pkgLists += @($fw.topLevelPackages)
                    }
                    if ($fw.PSObject.Properties['transitivePackages'] -and $null -ne $fw.transitivePackages) {
                        $pkgLists += @($fw.transitivePackages)
                    }

                    foreach ($pkg in $pkgLists) {
                        if ($null -ne $pkg -and $pkg.PSObject.Properties['vulnerabilities'] -and $null -ne $pkg.vulnerabilities) {
                            foreach ($vuln in @($pkg.vulnerabilities)) {
                                $findings.Add("$($project.path): $($pkg.id) $($pkg.resolvedVersion) [$($vuln.severity)] $($vuln.advisoryurl)")
                            }
                        }
                    }
                }
            }
        }

        if ($findings.Count -gt 0) {
            Write-Host '::error::Vulnerable NuGet packages detected:' -ForegroundColor Red
            foreach ($item in $findings) {
                Write-Host "  - $item" -ForegroundColor Red
            }
            exit 1
        }

        Write-Host '==> [Audit] Passed (0 vulnerable packages).' -ForegroundColor Green
    }

    function Invoke-FormatGate {
        param([bool]$ApplyFix)

        if ($ApplyFix) {
            Write-Host '==> [Format] Formatting NetClip.sln using .editorconfig...' -ForegroundColor Cyan
            & dotnet format $solutionPath --no-restore
            if ($LASTEXITCODE -ne 0) {
                exit $LASTEXITCODE
            }
            Write-Host '==> [Format] Formatting applied.' -ForegroundColor Green
            return
        }

        Write-Host '==> [Format] Verifying zero format drift (dotnet format --verify-no-changes)...' -ForegroundColor Cyan
        & dotnet format $solutionPath --verify-no-changes --no-restore
        if ($LASTEXITCODE -ne 0) {
            Write-Host '::error::Code formatting drift detected. Run: powershell -ExecutionPolicy Bypass -File scripts/lint.ps1 -Mode Format -Fix' -ForegroundColor Red
            exit $LASTEXITCODE
        }

        Write-Host '==> [Format] Passed (zero format drift).' -ForegroundColor Green
    }

    function Invoke-AnalyzersGate {
        param(
            [string]$BuildConfiguration,
            [bool]$UseSingleProc
        )

        Write-Host "==> [Analyzers] Building NetClip.sln ($BuildConfiguration, EnforceCodeStyleInBuild=true, TreatWarningsAsErrors=true)..." -ForegroundColor Cyan
        $buildArgs = @('build', $solutionPath, '--configuration', $BuildConfiguration, '--no-restore', '-p:TreatWarningsAsErrors=true')
        if ($UseSingleProc) {
            $buildArgs += @('-m:1', '/nodeReuse:false')
        }
        & dotnet @buildArgs
        if ($LASTEXITCODE -ne 0) {
            exit $LASTEXITCODE
        }

        Write-Host '==> [Analyzers] Passed (0 warnings, 0 errors).' -ForegroundColor Green
    }

    function Invoke-ArchitectureGate {
        param(
            [string]$BuildConfiguration,
            [bool]$SkipBuild,
            [bool]$UseSingleProc
        )

        Write-Host '==> [Architecture] Running NetClip.Tests.Architecture (incl. Compliance guardrails)...' -ForegroundColor Cyan
        $testScript = Join-Path $scriptsDir 'test.ps1'
        if ($SkipBuild) {
            & $testScript -Configuration $BuildConfiguration -Category Architecture -NoBuild
        }
        elseif ($UseSingleProc) {
            & $testScript -Configuration $BuildConfiguration -Category Architecture -SingleProc
        }
        else {
            & $testScript -Configuration $BuildConfiguration -Category Architecture
        }

        if ($LASTEXITCODE -ne 0) {
            exit $LASTEXITCODE
        }

        Write-Host '==> [Architecture] Passed.' -ForegroundColor Green
    }

    function Invoke-ScriptsGate {
        Write-Host '==> [Scripts] Running PSScriptAnalyzer across scripts/ (PS 5.1 + 7.x compatibility)...' -ForegroundColor Cyan
        $module = Get-Module -ListAvailable -Name 'PSScriptAnalyzer' | Sort-Object Version -Descending | Select-Object -First 1
        if ($null -eq $module) {
            Write-Host '::error::PSScriptAnalyzer module is not installed.' -ForegroundColor Red
            Write-Host 'Install it via: Install-Module -Name PSScriptAnalyzer -Scope CurrentUser -Force' -ForegroundColor Yellow
            exit 1
        }

        Import-Module -Name $module.Path -Force
        $results = @(Invoke-ScriptAnalyzer -Path $scriptsDir -Recurse -Settings $psaSettingsPath)
        if ($results.Count -gt 0) {
            Write-Host "::error::PSScriptAnalyzer reported $($results.Count) issue(s):" -ForegroundColor Red
            foreach ($r in $results) {
                Write-Host ("  [{0}] {1}:{2} ({3}) {4}" -f $r.Severity, $r.ScriptName, $r.Line, $r.RuleName, $r.Message) -ForegroundColor Red
            }
            exit 1
        }

        Write-Host '==> [Scripts] Passed (0 PSScriptAnalyzer issues).' -ForegroundColor Green
    }

    switch ($Mode) {
        'All' {
            Invoke-AuditGate -SkipRestore:$NoRestore.IsPresent
            Invoke-FormatGate -ApplyFix:$Fix.IsPresent
            Invoke-AnalyzersGate -BuildConfiguration $Configuration -UseSingleProc:$SingleProc.IsPresent
            Invoke-ArchitectureGate -BuildConfiguration $Configuration -SkipBuild:$true -UseSingleProc:$SingleProc.IsPresent
            Invoke-ScriptsGate
        }
        'Audit' {
            Invoke-AuditGate -SkipRestore:$NoRestore.IsPresent
        }
        'Format' {
            if (-not $NoRestore) {
                & dotnet restore $solutionPath
                if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            }
            Invoke-FormatGate -ApplyFix:$Fix.IsPresent
        }
        'Analyzers' {
            if (-not $NoRestore) {
                & dotnet restore $solutionPath
                if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            }
            Invoke-AnalyzersGate -BuildConfiguration $Configuration -UseSingleProc:$SingleProc.IsPresent
        }
        'Architecture' {
            Invoke-ArchitectureGate -BuildConfiguration $Configuration -SkipBuild:$false -UseSingleProc:$SingleProc.IsPresent
        }
        'Scripts' {
            Invoke-ScriptsGate
        }
    }

    Write-Host "==> NetClip lint ($Mode) completed successfully." -ForegroundColor Green
}
finally {
    Pop-Location
}
