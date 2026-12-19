<#
.SYNOPSIS
    Launches the UNA Windows .NET MAUI Blazor Hybrid prototype in an isolated, disposable demo environment.

.DESCRIPTION
    Creates a brand-new isolated run directory per session (or reopens an existing run folder via -ReopenRun)
    and sets UNA_DB_PATH, UNA_ML_ARTIFACT_DIR, UNA_EXPORT_DIR (unless -NativeSaveDialog is passed),
    and WEBVIEW2_USER_DATA_FOLDER strictly for the child UNAFinal.exe process.
    Never modifies the standard packaged/local production AppData database or stores passwords in manifests/logs.
#>
[CmdletBinding()]
param(
    [string]$ReopenRun = '',
    [string]$DemoConnectionString = 'Server=.\SQLEXPRESS;Database=UNA_Demo_DB;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=True',
    [switch]$UseSqliteFallback,
    [switch]$SeedDemo,
    [switch]$NativeSaveDialog,
    [switch]$Build,
    [switch]$NoWait
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$projPath = Join-Path $repoRoot 'UNAFinal.csproj'
$prepProj = Join-Path $repoRoot 'Tools\UnaDemoPrep\UnaDemoPrep.csproj'
$exePath = Join-Path $repoRoot 'bin\Debug\net10.0-windows10.0.19041.0\win-x64\UNAFinal.exe'

if ($Build -or -not (Test-Path $exePath)) {
    Write-Host "Building UNA Windows desktop binary..." -ForegroundColor Cyan
    & dotnet build $projPath -f net10.0-windows10.0.19041.0 --no-restore --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Windows MAUI build failed with exit code $LASTEXITCODE."
    }
}

$prodLocalState = Join-Path $env:LOCALAPPDATA 'Packages\com.companyname.unafinal\LocalState\una_cbss.db'
$prodExistsBefore = Test-Path $prodLocalState
$prodTimestampBefore = if ($prodExistsBefore) { (Get-Item $prodLocalState).LastWriteTimeUtc.ToString('o') } else { 'NONE' }

if (-not [string]::IsNullOrWhiteSpace($ReopenRun)) {
    $runDir = [System.IO.Path]::GetFullPath($ReopenRun)
    if (-not (Test-Path $runDir)) {
        throw "Requested -ReopenRun directory does not exist: $runDir"
    }
    $modeLabel = 'REOPENED'
} else {
    $preferredBase = if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) { Join-Path $env:LOCALAPPDATA 'UNA-Phase7-DemoRuns' } else { Join-Path $env:TEMP 'UNA-Phase7-DemoRuns' }
    $demoBase = $preferredBase
    try {
        New-Item -ItemType Directory -Path $demoBase -Force -ErrorAction Stop | Out-Null
    } catch {
        $demoBase = Join-Path $env:TEMP 'UNA-Phase7-DemoRuns'
    }
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $suffix = [Guid]::NewGuid().ToString('N').Substring(0, 6)
    $runDir = Join-Path $demoBase "run-$stamp-$suffix"
    $modeLabel = 'NEW_ISOLATED_RUN'
}

if ($runDir -like '*com.companyname.unafinal*') {
    throw "ISOLATION ABORTED: Run directory '$runDir' targets the production AppData folder."
}

if (-not $UseSqliteFallback -and ($DemoConnectionString -match '(?i)(Database|Initial Catalog)\s*=\s*UNA_DB\b')) {
    throw "ISOLATION ABORTED: Demo connection string must target an isolated database (such as UNA_Demo_DB), never primary UNA_DB."
}

$dbPath = Join-Path $runDir 'una-demo.db'
$mlDir = Join-Path $runDir 'ml-artifacts'
$expDir = Join-Path $runDir 'exports'
$wv2Dir = Join-Path $runDir 'webview2-data'

New-Item -ItemType Directory -Path $runDir, $mlDir, $expDir, $wv2Dir -Force | Out-Null

$prepExe = Join-Path $repoRoot 'Tools\UnaDemoPrep\bin\Debug\net10.0\UnaDemoPrep.exe'
$prepConfig = Join-Path $repoRoot 'Tools\UnaDemoPrep\NuGet.config'
if (-not (Test-Path $prepExe)) {
    & dotnet restore $prepProj --configfile $prepConfig --nologo
    & dotnet build $prepProj --no-restore --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Demo preparation tool build failed cleanly with exit code $LASTEXITCODE."
    }
}

if ($UseSqliteFallback) {
    if ($SeedDemo -or (-not (Test-Path $dbPath) -and [string]::IsNullOrWhiteSpace($ReopenRun))) {
        Write-Host "Preparing fictional demo dataset in isolated SQLite database..." -ForegroundColor Cyan
        & dotnet run --project $prepProj --no-build --nologo -- --db $dbPath --ml $mlDir
        if ($LASTEXITCODE -ne 0) {
            throw "Demo database preparation failed cleanly with exit code $LASTEXITCODE."
        }
    } elseif (Test-Path $dbPath) {
        & dotnet run --project $prepProj --no-build --nologo -- --db $dbPath --ml $mlDir --verify-only
    }
} else {
    $prepArgs = if ($SeedDemo -or [string]::IsNullOrWhiteSpace($ReopenRun)) { @('--connection', $DemoConnectionString, '--ml', $mlDir) } else { @('--connection', $DemoConnectionString, '--ml', $mlDir, '--verify-only') }
    Write-Host "Preparing/verifying isolated SQL Server demo database (UNA_Demo_DB)..." -ForegroundColor Cyan
    & dotnet run --project $prepProj --no-build --nologo -- @prepArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Demo SQL Server database preparation failed cleanly with exit code $LASTEXITCODE."
    }
}

$exeHash = (Get-FileHash $exePath -Algorithm SHA256).Hash
$manifestPath = Join-Path $runDir 'run-manifest.txt'
$manifestLines = @(
    "Mode=$modeLabel"
    "StartedLocal=$(Get-Date -Format 'o')"
    "Executable=$exePath"
    "ExecutableSha256=$exeHash"
    "IsolatedRunDir=$runDir"
    "DatabaseMode=$(if ($UseSqliteFallback) { "SQLite ($dbPath)" } else { 'SQL Server (UNA_Demo_DB)' })"
    "UNA_ML_ARTIFACT_DIR=$mlDir"
    "UNA_EXPORT_DIR=$(if ($NativeSaveDialog) { '<UNSET_FOR_NATIVE_PICKER>' } else { $expDir })"
    "WEBVIEW2_USER_DATA_FOLDER=$wv2Dir"
    "ProductionDbBefore=$prodExistsBefore ($prodTimestampBefore)"
)
$manifestLines | Set-Content -Path $manifestPath -Encoding UTF8

Write-Host ""
Write-Host "=== UNA Isolated Demo Launch ($modeLabel) ===" -ForegroundColor Green
Write-Host "Run Folder : $runDir"
Write-Host "Database   : $(if ($UseSqliteFallback) { $dbPath } else { 'SQL Server UNA_Demo_DB (.\SQLEXPRESS)' })"
Write-Host "ML Folder  : $mlDir"
Write-Host "Exports    : $(if ($NativeSaveDialog) { '(Native Windows FileSavePicker enabled - pick isolated exports folder manually)' } else { $expDir })"
Write-Host "WebView2   : $wv2Dir"
Write-Host "Reopen Cmd : .\scripts\launch-una-demo.ps1 -ReopenRun `"$runDir`""
Write-Host "Prod DB    : Untouched (Exists=$prodExistsBefore)"
Write-Host ""

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $exePath
$psi.WorkingDirectory = Split-Path $exePath
$psi.UseShellExecute = $false
if ($UseSqliteFallback) {
    [void]$psi.Environment.Remove('UNA_DB_CONNECTION')
    [void]$psi.Environment.Remove('ConnectionStrings__UnaDatabase')
    $psi.Environment['UNA_DB_PATH'] = $dbPath
} else {
    [void]$psi.Environment.Remove('UNA_DB_PATH')
    $psi.Environment['UNA_DB_CONNECTION'] = $DemoConnectionString
}
$psi.Environment['UNA_ML_ARTIFACT_DIR'] = $mlDir
$psi.Environment['WEBVIEW2_USER_DATA_FOLDER'] = $wv2Dir
if ($NativeSaveDialog) {
    [void]$psi.Environment.Remove('UNA_EXPORT_DIR')
} else {
    $psi.Environment['UNA_EXPORT_DIR'] = $expDir
}

$proc = [System.Diagnostics.Process]::Start($psi)
if ($null -eq $proc) {
    throw "Failed to launch UNAFinal.exe."
}

if (-not $NoWait) {
    Write-Host "UNA is running (PID $($proc.Id)). Close the app window when finished to record post-run isolation checks..." -ForegroundColor Yellow
    $proc.WaitForExit()
    $prodExistsAfter = Test-Path $prodLocalState
    $prodTimestampAfter = if ($prodExistsAfter) { (Get-Item $prodLocalState).LastWriteTimeUtc.ToString('o') } else { 'NONE' }
    Write-Host "UNA exited cleanly (Code $($proc.ExitCode)). Production DB after run: Exists=$prodExistsAfter ($prodTimestampAfter)"
    if ($prodExistsBefore -ne $prodExistsAfter -or $prodTimestampBefore -ne $prodTimestampAfter) {
        throw "ISOLATION ALERT: Production AppData database state changed during run!"
    }
    Write-Host "Isolation verified: production AppData untouched. Run data preserved at: $runDir" -ForegroundColor Green
} else {
    Write-Host "Launched UNAFinal.exe (PID $($proc.Id)) in background (-NoWait)."
}
