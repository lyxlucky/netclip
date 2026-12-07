<#
.SYNOPSIS
    Builds NetClip Windows x64 Inno Setup installer and generates SHA256SUMS.txt.
    Compatible with Windows PowerShell 5.1 and PowerShell 7+ (pwsh).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts/build-installer.ps1
    powershell -ExecutionPolicy Bypass -File scripts/build-installer.ps1 -Version 1.2.0 -OutputDir dist
    powershell -ExecutionPolicy Bypass -File scripts/build-installer.ps1 -Version 1.2.0 -SkipPublish -PublishDir dist/win-x64-sc
#>
[CmdletBinding()]
param(
    [string]$Version = '',

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$Runtime = 'win-x64',

    [bool]$SelfContained = $true,

    [switch]$SkipPublish,

    [string]$PublishDir = '',

    [string]$OutputDir = 'dist',

    [string]$OutputBaseFilename = 'NetClip-Setup-win-x64',

    [string]$IsccPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-IsccExecutable {
    param([string]$ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (Test-Path -LiteralPath $ExplicitPath -PathType Leaf) {
            return (Resolve-Path -LiteralPath $ExplicitPath).Path
        }
        throw "Specified ISCC.exe path does not exist: $ExplicitPath"
    }

    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($null -ne $cmd -and -not [string]::IsNullOrWhiteSpace($cmd.Source)) {
        return $cmd.Source
    }

    $candidates = @(
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe',
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )

    foreach ($regPath in @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
        'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1'
    )) {
        if (Test-Path $regPath) {
            try {
                $installLoc = (Get-ItemProperty -Path $regPath -Name InstallLocation -ErrorAction Stop).InstallLocation
                if (-not [string]::IsNullOrWhiteSpace($installLoc)) {
                    $candidates += (Join-Path $installLoc 'ISCC.exe')
                }
            }
            catch {
                Write-Verbose "Skipping registry key '$regPath': $($_.Exception.Message)"
            }
        }
    }

    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }

    return $null
}

function Resolve-ProjectVersion {
    param([string]$CsprojPath)

    [xml]$proj = Get-Content -LiteralPath $CsprojPath -Raw
    foreach ($pg in @($proj.Project.PropertyGroup)) {
        if ($null -ne $pg -and $pg.PSObject.Properties['Version'] -and -not [string]::IsNullOrWhiteSpace([string]$pg.Version)) {
            return ([string]$pg.Version).Trim()
        }
    }
    return '1.0.0'
}

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    $appProject = Join-Path $repoRoot 'src\NetClip.App\NetClip.App.csproj'
    $issScript = Join-Path $repoRoot 'installer\NetClip.iss'

    if (-not (Test-Path -LiteralPath $issScript -PathType Leaf)) {
        throw "Inno Setup script not found: $issScript"
    }

    $iscc = Resolve-IsccExecutable -ExplicitPath $IsccPath
    if ([string]::IsNullOrWhiteSpace($iscc)) {
        Write-Host ""
        Write-Host "ERROR: Inno Setup 6 (ISCC.exe) was not found on this machine." -ForegroundColor Red
        Write-Host "Install it via one of the following options and re-run this script:" -ForegroundColor Yellow
        Write-Host "  winget install --id JRSoftware.InnoSetup -e" -ForegroundColor Cyan
        Write-Host "  choco install innosetup -y" -ForegroundColor Cyan
        Write-Host "  Or download from: https://jrsoftware.org/isdl.php" -ForegroundColor Cyan
        exit 1
    }

    if ([string]::IsNullOrWhiteSpace($Version)) {
        $Version = Resolve-ProjectVersion -CsprojPath $appProject
    }

    $semver = $Version.Trim().TrimStart('v', 'V')
    if (-not ($semver -match '^\d+\.\d+\.\d+')) {
        throw "Invalid SemVer version: '$Version' (expected e.g. 1.0.0 or v1.2.0)"
    }
    $coreVersion = ($semver -split '-')[0]
    $assemblyVersion = "$coreVersion.0"

    $resolvedOutputDir = if ([System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $repoRoot $OutputDir }
    New-Item -ItemType Directory -Force -Path $resolvedOutputDir | Out-Null

    if ([string]::IsNullOrWhiteSpace($PublishDir)) {
        $variantSuffix = if ($SelfContained) { 'sc' } else { 'fdd' }
        $resolvedPublishDir = Join-Path $resolvedOutputDir "$Runtime-$variantSuffix"
    }
    else {
        $resolvedPublishDir = if ([System.IO.Path]::IsPathRooted($PublishDir)) { $PublishDir } else { Join-Path $repoRoot $PublishDir }
    }

    if (-not $SkipPublish) {
        Write-Host "==> Publishing NetClip v$semver ($Runtime, SelfContained=$SelfContained)..." -ForegroundColor Cyan
        $scArg = if ($SelfContained) { 'true' } else { 'false' }
        & dotnet publish $appProject `
            -c $Configuration `
            -r $Runtime `
            --self-contained $scArg `
            "-p:Version=$semver" `
            "-p:AssemblyVersion=$assemblyVersion" `
            "-p:FileVersion=$assemblyVersion" `
            -p:PublishSingleFile=true `
            -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:DebugType=none `
            -p:DebugSymbols=false `
            -o $resolvedPublishDir
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        Get-ChildItem -LiteralPath $resolvedPublishDir -Filter '*.pdb' -File -ErrorAction SilentlyContinue |
            Remove-Item -Force -ErrorAction SilentlyContinue
    }

    $exePath = Join-Path $resolvedPublishDir 'NetClip.exe'
    if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
        throw "Published NetClip.exe not found at: $exePath"
    }

    Write-Host "==> Compiling Inno Setup installer using: $iscc" -ForegroundColor Cyan
    & $iscc `
        "/DMyAppVersion=$semver" `
        "/DMySourceDir=$resolvedPublishDir" `
        "/DMyOutputDir=$resolvedOutputDir" `
        "/DMyOutputBaseFilename=$OutputBaseFilename" `
        $issScript
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $installerPath = Join-Path $resolvedOutputDir "$OutputBaseFilename.exe"
    if (-not (Test-Path -LiteralPath $installerPath -PathType Leaf)) {
        throw "Expected installer output was not generated: $installerPath"
    }

    # Generate SHA256SUMS.txt covering all release packages in OutputDir
    $artifacts = @(Get-ChildItem -LiteralPath $resolvedOutputDir -File |
        Where-Object { $_.Extension -in @('.exe', '.zip') } |
        Sort-Object Name)

    $checksumLines = New-Object System.Collections.Generic.List[string]
    foreach ($file in $artifacts) {
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $checksumLines.Add("$hash  $($file.Name)")
    }

    $checksumsPath = Join-Path $resolvedOutputDir 'SHA256SUMS.txt'
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllLines($checksumsPath, $checksumLines, $utf8NoBom)

    $sizeMb = [Math]::Round((Get-Item -LiteralPath $installerPath).Length / 1MB, 2)
    Write-Host ""
    Write-Host "==> Installer built successfully:" -ForegroundColor Green
    Write-Host "    Installer : $installerPath ($sizeMb MB)" -ForegroundColor Green
    Write-Host "    Checksums : $checksumsPath" -ForegroundColor Green
}
finally {
    Pop-Location
}
