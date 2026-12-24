<#
.SYNOPSIS
  Builds AdventureWorks from Microsoft's install script and creates the read-only login the app uses.

.DESCRIPTION
  Run this yourself, from the project folder, after installing SQL Server and sqlcmd (see README).
  It is safe to run again; each step skips itself when it is already done.

  1. Downloads Microsoft's AdventureWorks OLTP install script and CSV data (about 95 MB, from
     github.com/microsoft/sql-server-samples) into -DataPath, unless instawdb.sql is already there.
  2. Builds the database with sqlcmd (takes several minutes). Errors about FULLTEXT are expected on
     editions without full-text search and don't matter here.
  3. Turns on SQL Server logins (mixed mode), so the app can use a SQL login. Restarting the
     service needs an administrator PowerShell.
  4. Creates the read-only login t2s_reader with a random password, and saves the app's two
     connection strings with "dotnet user-secrets" (stored in your user profile, not in this folder).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\setup\Setup-Database.ps1
#>
param(
    [string]$Server = "localhost\SQLEXPRESS",
    [string]$DatabaseName = "AdventureWorks",
    [string]$DataPath = "C:\Samples\AdventureWorks\",
    [switch]$SkipDownload,
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"   # Invoke-WebRequest is very slow with the progress bar on
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$projectRoot = Split-Path -Parent $PSScriptRoot
if (-not $DataPath.EndsWith("\")) { $DataPath += "\" }

function Get-SqlScalar([string]$Query) {
    $out = & sqlcmd -S $Server -E -C -b -h -1 -W -Q "SET NOCOUNT ON; $Query"
    if ($LASTEXITCODE -ne 0) { throw "sqlcmd failed on: $Query" }
    $value = $out | Where-Object { $_ -and $_.Trim() } | Select-Object -Last 1
    if ($null -eq $value) { return "" }
    return $value.Trim()
}

function Wait-ForServer {
    for ($i = 0; $i -lt 30; $i++) {
        & sqlcmd -S $Server -E -C -b -Q "SELECT 1" *> $null
        if ($LASTEXITCODE -eq 0) { return }
        Start-Sleep -Seconds 2
    }
    throw "SQL Server at $Server isn't answering."
}

# 0. Tools ------------------------------------------------------------------------------------
Write-Host "Checking tools..." -ForegroundColor Cyan
if (-not (Get-Command sqlcmd -ErrorAction SilentlyContinue)) {
    throw "sqlcmd not found. Install it (winget install Microsoft.Sqlcmd), then open a new PowerShell window."
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "dotnet not found. Install the .NET 10 SDK (winget install Microsoft.DotNet.SDK.10), then open a new PowerShell window."
}
Wait-ForServer
Write-Host "  SQL Server at $Server is answering."

# 1. Download the install script and data -----------------------------------------------------
$installScript = Join-Path $DataPath "instawdb.sql"
if ($SkipDownload -or (Test-Path $installScript)) {
    Write-Host "Install script already in $DataPath; skipping the download." -ForegroundColor Cyan
}
else {
    Write-Host "Downloading the AdventureWorks install script and data (about 95 MB) to $DataPath ..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $DataPath | Out-Null
    $api = "https://api.github.com/repos/microsoft/sql-server-samples/contents/samples/databases/adventure-works/oltp-install-script"
    $files = Invoke-RestMethod -Uri $api -Headers @{ "User-Agent" = "adventureworks-setup" }
    foreach ($file in ($files | Where-Object { $_.type -eq "file" })) {
        Write-Host "  $($file.name)"
        Invoke-WebRequest -Uri $file.download_url -OutFile (Join-Path $DataPath $file.name) -UseBasicParsing
    }
}

# 2. Build the database ------------------------------------------------------------------------
$exists = Get-SqlScalar "SELECT COUNT(*) FROM sys.databases WHERE name = N'$DatabaseName'"
if ($SkipBuild -or $exists -eq "1") {
    Write-Host "Database $DatabaseName already exists; skipping the build." -ForegroundColor Cyan
}
else {
    Write-Host "Building $DatabaseName (several minutes; FULLTEXT errors are expected on Express)..." -ForegroundColor Cyan
    # The install script fixes its data path and database name with :setvar, which overrides sqlcmd -v,
    # so point a copy of it at our values.
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    $text = [IO.File]::ReadAllText($installScript, [Text.Encoding]::UTF8)
    $text = $text -replace ':setvar SqlSamplesSourceDataPath "[^"]*"', (':setvar SqlSamplesSourceDataPath "' + $DataPath + '"')
    $text = $text -replace ':setvar DatabaseName "[^"]*"', (':setvar DatabaseName "' + $DatabaseName + '"')

    # The raw CSV files from GitHub end their rows with LF only, but BULK INSERT reads the install script's
    # ROWTERMINATOR '\n' and '&|\n' as CRLF, so every load from Person.BusinessEntity on fails (0 orders).
    # Add the missing CR to those row ends. Latin-1 maps each byte to one character, so nothing else changes.
    $latin1 = [Text.Encoding]::GetEncoding(28591)
    foreach ($load in [regex]::Matches($text, "FROM '\$\(SqlSamplesSourceDataPath\)([^']+)'\s*WITH\s*\(([^)]*)\)")) {
        $rowEnd = [regex]::Match($load.Groups[2].Value, "ROWTERMINATOR\s*=\s*'([^']*)'").Groups[1].Value
        if ($rowEnd -ne '\n' -and $rowEnd -ne '&|\n') { continue }
        $csv = Join-Path $DataPath $load.Groups[1].Value
        $data = $latin1.GetString([IO.File]::ReadAllBytes($csv))
        $fixed = if ($rowEnd -eq '\n') { $data -replace '(?<!\r)\n', "`r`n" } else { $data -replace '&\|\n', "&|`r`n" }
        if ($fixed.Length -ne $data.Length) {
            [IO.File]::WriteAllBytes($csv, $latin1.GetBytes($fixed))
            Write-Host "  Fixed row endings in $($load.Groups[1].Value)"
        }
    }

    $patched = Join-Path $env:TEMP "instawdb_patched.sql"
    [IO.File]::WriteAllText($patched, $text, $utf8)

    # No -b here: the script should carry on past the full-text statements if they fail.
    & sqlcmd -S $Server -E -C -i $patched | Out-File (Join-Path $env:TEMP "instawdb_output.txt") -Encoding utf8
    Write-Host "  Build output saved to $(Join-Path $env:TEMP 'instawdb_output.txt')"

    $exists = Get-SqlScalar "SELECT COUNT(*) FROM sys.databases WHERE name = N'$DatabaseName'"
    if ($exists -ne "1") { throw "The build didn't create $DatabaseName. Check the build output file for the first error." }
}

$orders = Get-SqlScalar "SELECT CONCAT(COUNT(*), ' orders, ', CONVERT(char(10), MIN(OrderDate), 23), ' to ', CONVERT(char(10), MAX(OrderDate), 23)) FROM [$DatabaseName].Sales.SalesOrderHeader"
Write-Host "  $DatabaseName has $orders (expected: 31465 orders, 2022-05-30 to 2025-06-29)."

# 3. Mixed-mode authentication -----------------------------------------------------------------
$windowsOnly = Get-SqlScalar "SELECT CONVERT(int, SERVERPROPERTY('IsIntegratedSecurityOnly'))"
if ($windowsOnly -eq "1") {
    Write-Host "Turning on SQL Server logins (mixed mode)..." -ForegroundColor Cyan
    & sqlcmd -S $Server -E -C -b -Q "EXEC master.dbo.xp_instance_regwrite N'HKEY_LOCAL_MACHINE', N'Software\Microsoft\MSSQLServer\MSSQLServer', N'LoginMode', REG_DWORD, 2;"
    if ($LASTEXITCODE -ne 0) { throw "Couldn't switch on mixed mode." }

    $instance = "MSSQLSERVER"
    if ($Server -match '\\(.+)$') { $instance = $Matches[1] }
    $serviceName = "MSSQLSERVER"
    if ($instance -ne "MSSQLSERVER") { $serviceName = "MSSQL`$$instance" }
    try {
        Restart-Service -Name $serviceName -Force -ErrorAction Stop
        Write-Host "  Restarted $serviceName."
        Wait-ForServer
    }
    catch {
        Write-Warning "Couldn't restart $serviceName. That needs an administrator PowerShell."
        Write-Warning "Restart it (Restart-Service '$serviceName' -Force as administrator), then run this script again."
        exit 1
    }
}
else {
    Write-Host "SQL Server logins are already on." -ForegroundColor Cyan
}

# 4. Read-only login and connection strings ----------------------------------------------------
Write-Host "Creating the read-only login t2s_reader..." -ForegroundColor Cyan
$alphabet = [char[]]"ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789"
$bytes = New-Object byte[] 24
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$password = "Rw7-" + (-join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] }))

& sqlcmd -S $Server -E -C -b -i (Join-Path $projectRoot "Database\create_readonly_login.sql") `
    -v "DatabaseName=$DatabaseName" -v "ReaderPassword=$password"
if ($LASTEXITCODE -ne 0) { throw "Creating the read-only login failed." }

$readOnly = "Server=$Server;Database=$DatabaseName;User Id=t2s_reader;Password=$password;TrustServerCertificate=True;Encrypt=True;Application Name=ReportingAssistant"
$admin = "Server=$Server;Database=$DatabaseName;Integrated Security=True;TrustServerCertificate=True;Encrypt=True;Application Name=ReportingAssistant-admin"
& dotnet user-secrets set "ConnectionStrings:ReadOnly" $readOnly --project $projectRoot | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Saving the read-only connection string with dotnet user-secrets failed." }
& dotnet user-secrets set "ConnectionStrings:Admin" $admin --project $projectRoot | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Saving the admin connection string with dotnet user-secrets failed." }
Write-Host "  Saved both connection strings with dotnet user-secrets."

Write-Host ""
Write-Host "Done. Next, from the project folder:" -ForegroundColor Green
Write-Host "  dotnet run -- doctor"
Write-Host "  dotnet run -- ask `"How many orders did we take in 2024?`""
