<#
.SYNOPSIS
  Runs the Phase 6 load test: the real API (Release build) against its own SQL Server container, with WireMock
  standing in for both time providers, driven by k6. Then checks database integrity and provider call counts.

.DESCRIPTION
  Everything runs on this machine. The SQL Server password and the load-test employees' password are generated for
  this run and never written to disk. The load-test Compose project ("attendance-loadtest") is removed at the end,
  including its volumes; the development database is not touched. Results go to tests/load/results (not committed).

  WireMock answers in about 80 ms with fixed per-zone UTC offsets. The results describe this application under these
  conditions, not the performance, limits or capacity of the real time providers.
#>
[CmdletBinding()]
param(
    [int] $ApiPort = 7093,
    [switch] $KeepEnvironment
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$loadDir = $PSScriptRoot
$results = Join-Path $loadDir 'results'
$compose = @('compose', '-f', (Join-Path $loadDir 'docker-compose.loadtest.yml'))
$wiremock = 'http://127.0.0.1:8089'
$runId = Get-Date -Format 'yyyyMMddHHmmss'

function New-Secret([int] $length = 24) {
    $chars = 'abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789'.ToCharArray()
    $bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes($length)
    'Lt-' + (-join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })) + '-9a'
}

function Invoke-Docker([string[]] $arguments) {
    & docker @arguments
    if ($LASTEXITCODE -ne 0) { throw "docker $($arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

function Get-ProviderCalls {
    $count = { param($path) (Invoke-RestMethod -Method Post -Uri "$wiremock/__admin/requests/count" -ContentType 'application/json' `
        -Body (@{ method = 'GET'; urlPath = $path } | ConvertTo-Json)).count }
    [pscustomobject]@{ IpGeolocation = & $count '/v3/timezone'; TimeZoneDb = & $count '/v2.1/get-time-zone' }
}

function Get-Integrity([string] $group) {
    $lines = Get-Content (Join-Path $loadDir 'integrity.sql') -Raw | & docker @compose exec -T sqlserver /bin/sh -c `
        "SQLCMDPASSWORD=`"`$MSSQL_SA_PASSWORD`" /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -d Attendance -b -h -1 -W -s '|' -v Group=$group RunId=$runId -i /dev/stdin"
    if ($LASTEXITCODE -ne 0) { throw "integrity query failed: $lines" }
    $values = [ordered]@{}
    foreach ($line in $lines) { if ($line -match '^(\w+)\|(\d+)$') { $values[$Matches[1]] = [int]$Matches[2] } }
    [pscustomobject]$values
}

function Invoke-K6([string] $script, [hashtable] $environment) {
    $envArgs = $environment.GetEnumerator() | ForEach-Object { '-e'; "$($_.Key)=$($_.Value)" }
    & docker @compose run --rm @envArgs k6 run --quiet "/scripts/$script" | Out-Host
    $LASTEXITCODE # 99 = a threshold failed; reported, not thrown, so the integrity checks still run
}

# --- Preflight: the WireMock stubs use fixed offsets; make sure they are right for today. ----------------------------
# (The runner's own clock is fine here: this is test tooling, not an attendance timestamp.)
$expected = @{ 'Europe/Zurich' = 1; 'America/New_York' = -5 }
foreach ($zone in $expected.Keys) {
    $actual = [TimeZoneInfo]::FindSystemTimeZoneById($zone).GetUtcOffset([DateTimeOffset]::UtcNow).TotalHours
    if ($actual -ne $expected[$zone]) {
        throw "The WireMock stubs use UTC$($expected[$zone]) for $zone, but today it is UTC$actual. Update tests/load/wiremock/mappings."
    }
}

New-Item -ItemType Directory -Force $results | Out-Null
Get-ChildItem $results -File | Remove-Item
$env:LOADTEST_SA_PASSWORD = New-Secret
$employeePassword = New-Secret
$api = $null

try {
    Write-Host '==> Starting SQL Server and WireMock (project attendance-loadtest)'
    Invoke-Docker ($compose + @('up', '-d', '--wait', 'sqlserver', 'wiremock'))

    Write-Host '==> Building the API (Release) and the web UI'
    & npm run build --prefix (Join-Path $root 'src/Attendance.Web') | Out-Null
    & dotnet build (Join-Path $root 'src/Attendance.Api') -c Release --nologo -v quiet | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed' }

    Write-Host "==> Starting the API on https://localhost:$ApiPort (Development seed, JSON console logs)"
    $apiEnv = @{
        ASPNETCORE_ENVIRONMENT                  = 'Development' # applies migrations and seeds the demo tenants
        ASPNETCORE_URLS                         = "https://localhost:$ApiPort"
        ConnectionStrings__Attendance           = "Server=127.0.0.1,14334;Database=Attendance;User Id=sa;Password=$($env:LOADTEST_SA_PASSWORD);TrustServerCertificate=True"
        TimeProviders__IpGeolocation__BaseUrl   = "$wiremock/"
        TimeProviders__IpGeolocation__ApiKey    = 'loadtest-ipgeolocation-key'
        TimeProviders__TimeZoneDb__BaseUrl      = "$wiremock/"
        TimeProviders__TimeZoneDb__ApiKey       = 'loadtest-timezonedb-key'
        RateLimiting__Login__PermitLimit        = '100000' # every virtual user signs in from the same address
        Logging__Console__FormatterName         = 'json'
        'Logging__LogLevel__Microsoft.AspNetCore' = 'Warning'
    }
    # Output goes straight to a file: reading it through PowerShell events cannot keep up, and a full stdout pipe
    # blocks the console logger and with it the requests.
    $apiLogPath = Join-Path $results 'api.log'
    foreach ($entry in $apiEnv.GetEnumerator()) { [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value) }
    try {
        $api = Start-Process dotnet -ArgumentList "`"$(Join-Path $root 'src/Attendance.Api/bin/Release/net10.0/Attendance.Api.dll')`"" `
            -WorkingDirectory (Join-Path $root 'src/Attendance.Api') -NoNewWindow -PassThru `
            -RedirectStandardOutput $apiLogPath -RedirectStandardError (Join-Path $results 'api-stderr.log')
    }
    finally {
        foreach ($key in $apiEnv.Keys) { [Environment]::SetEnvironmentVariable($key, $null) }
    }

    $deadline = (Get-Date).AddSeconds(90)
    while ($true) {
        try { if ((Invoke-WebRequest "https://localhost:$ApiPort/health/ready" -SkipCertificateCheck -TimeoutSec 5).StatusCode -eq 200) { break } } catch { }
        if ($api.HasExited -or (Get-Date) -gt $deadline) { throw "The API did not become ready; see $apiLogPath" }
        Start-Sleep -Seconds 1
    }

    $k6Env = @{
        BASE_URL                   = "https://host.docker.internal:$ApiPort"
        RUN_ID                     = $runId
        LOADTEST_EMPLOYEE_PASSWORD = $employeePassword
        DEMO_PASSWORD              = 'Demo-Attendance-2026' # committed development seed password (appsettings.Development.json)
    }

    Write-Host '==> Steady load: 40 virtual users for 3 minutes'
    Invoke-RestMethod -Method Delete "$wiremock/__admin/requests" | Out-Null
    $steadyExit = Invoke-K6 'steady.js' $k6Env
    $steadyCalls = Get-ProviderCalls
    $steadyDb = Get-Integrity 's'

    Write-Host '==> Contention bursts'
    Invoke-RestMethod -Method Delete "$wiremock/__admin/requests" | Out-Null
    $contentionExit = Invoke-K6 'contention.js' $k6Env
    $contentionCalls = Get-ProviderCalls
    $contentionDb = Get-Integrity 'c'

    $readyAfter = Invoke-RestMethod "https://localhost:$ApiPort/health/ready" -SkipCertificateCheck

    # --- Logs: JSON, with TraceId/TenantId/UserId on authenticated requests, and no secrets. -----------------------
    # The API is still running and may be in the middle of writing a line: only complete lines (ending in a newline)
    # are read, so the last element after the split (empty or unfinished) is dropped.
    Start-Sleep -Seconds 2
    $logLines = @((Get-Content $apiLogPath -Raw) -split "`r?`n" | Select-Object -SkipLast 1)
    $requestLogs = @($logLines | Where-Object { $_.StartsWith('{') } | ForEach-Object { $_ | ConvertFrom-Json } |
        Where-Object { $_.Category -eq 'Microsoft.AspNetCore.HttpLogging.HttpLoggingMiddleware' -and $_.State.Path -eq '/api/attendance/clock-in' })
    $withIds = @($requestLogs | Where-Object {
        $scopes = $_.Scopes
        ($scopes | Where-Object { $_.PSObject.Properties.Name -contains 'TraceId' }) -and
        ($scopes | Where-Object { $_.PSObject.Properties.Name -contains 'TenantId' -and $_.PSObject.Properties.Name -contains 'UserId' })
    })
    $allLogText = $logLines -join "`n"
    $leaks = @(@($employeePassword, 'Demo-Attendance-2026', $env:LOADTEST_SA_PASSWORD, 'loadtest-ipgeolocation-key', 'loadtest-timezonedb-key', 'apiKey=', 'XSRF-TOKEN', 'attendance.auth') |
        Where-Object { $allLogText.Contains($_) })
    $leakNames = $leaks | ForEach-Object {
        switch ($_) { $employeePassword { 'employee password' } $env:LOADTEST_SA_PASSWORD { 'SQL password' } default { $_ } }
    }

    $steady = Get-Content (Join-Path $results 'steady.json') -Raw | ConvertFrom-Json
    $contention = Get-Content (Join-Path $results 'contention.json') -Raw | ConvertFrom-Json
    $count = { param($summary, $name) $m = $summary.metrics.PSObject.Properties[$name]; if ($m) { [int]$m.Value.values.count } else { 0 } }

    $steadyCreated = (& $count $steady 'clock_in_created') + (& $count $steady 'clock_out_created')
    $contentionCreated = (& $count $contention 'clock_in_created') + (& $count $contention 'clock_out_created')
    $burstRequests = & $count $contention 'burst_requests'
    $p95 = { param($summary, $scenario) [math]::Round($summary.metrics.PSObject.Properties["http_req_duration{scenario:$scenario}"].Value.values.'p(95)') }

    $assertions = [ordered]@{
        'steady: k6 thresholds passed (p95 < 500 ms, no 5xx, all checks)'          = $steadyExit -eq 0
        'steady: clock-ins in database = clock-ins created by k6'                    = $steadyDb.clock_ins -eq (& $count $steady 'clock_in_created')
        'steady: clock-outs in database = clock-outs created by k6'                  = $steadyDb.clock_outs -eq (& $count $steady 'clock_out_created')
        'steady: provider calls = created operations (replays made none)'            = $steadyCalls.IpGeolocation -eq $steadyCreated
        'steady: fallback provider not called'                                       = $steadyCalls.TimeZoneDb -eq 0
        'contention: k6 thresholds passed (no 5xx, all checks; latency not enforced)' = $contentionExit -eq 0
        'contention: clock-ins in database = clock-ins created'                       = $contentionDb.clock_ins -eq (& $count $contention 'clock_in_created')
        'contention: clock-outs in database = clock-outs created'                    = $contentionDb.clock_outs -eq (& $count $contention 'clock_out_created')
        'contention: provider calls between created operations and burst requests'   = $contentionCalls.IpGeolocation -ge $contentionCreated -and $contentionCalls.IpGeolocation -le $burstRequests
        'API logs: clock-in request logs carry TraceId, TenantId and UserId'         = $requestLogs.Count -gt 0 -and $withIds.Count -eq $requestLogs.Count
        'API logs: no password, API key, CSRF token or cookie name'                  = $leaks.Count -eq 0
    }
    foreach ($db in @($steadyDb, $contentionDb)) {
        foreach ($name in 'employees_with_more_than_one_open_shift', 'duplicate_clock_in_request_ids', 'duplicate_clock_out_request_ids',
            'clock_out_before_clock_in', 'overlapping_shifts', 'shifts_in_another_tenant_than_their_employee', 'shifts_not_from_the_stub_provider') {
            $label = "$(if ($db -eq $steadyDb) { 'steady' } else { 'contention' }): $name = 0"
            $assertions[$label] = $db.$name -eq 0
        }
    }

    foreach ($key in @($assertions.Keys)) { $assertions[$key] = [bool]$assertions[$key] }

    $machine = Get-CimInstance Win32_Processor | Select-Object -First 1
    $result = [ordered]@{
        runId            = $runId
        machine          = [ordered]@{
            os = (Get-CimInstance Win32_OperatingSystem).Caption; cpu = $machine.Name.Trim()
            cores = $machine.NumberOfCores; logicalProcessors = $machine.NumberOfLogicalProcessors
            memoryGb = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)
            dotnet = (& dotnet --version); docker = (& docker version --format '{{.Server.Version}}')
        }
        steady           = [ordered]@{ k6Exit = $steadyExit; p95Ms = (& $p95 $steady 'steady'); providerCalls = $steadyCalls; database = $steadyDb; created = $steadyCreated }
        contention       = [ordered]@{ k6Exit = $contentionExit; p95Ms = (& $p95 $contention 'contention'); providerCalls = $contentionCalls; database = $contentionDb; created = $contentionCreated; burstRequests = $burstRequests }
        readyAfterRun    = $readyAfter
        requestLogs      = [ordered]@{ clockIn = $requestLogs.Count; withTraceTenantUser = $withIds.Count; sample = ($requestLogs | Select-Object -First 1) }
        logLeaks         = @($leakNames)
        assertions       = $assertions
    }
    $result | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $results 'run.json')

    Write-Host ''
    foreach ($a in $assertions.GetEnumerator()) { Write-Host ("{0}  {1}" -f $(if ($a.Value) { 'PASS' } else { 'FAIL' }), $a.Key) }
    Write-Host ("INFO  steady p95: {0} ms (threshold 500 ms); contention p95: {1} ms (reported, not enforced)" -f (& $p95 $steady 'steady'), (& $p95 $contention 'contention'))
    Write-Host "`nDetails: $results"
    if ($assertions.Values -contains $false) { exit 1 }
}
finally {
    if ($api -and -not $api.HasExited) { $api.Kill($true); $api.WaitForExit() }
    if (-not $KeepEnvironment) { & docker @compose --profile k6 down -v --remove-orphans 2>&1 | Out-Null }
    Remove-Item Env:LOADTEST_SA_PASSWORD -ErrorAction SilentlyContinue
}
