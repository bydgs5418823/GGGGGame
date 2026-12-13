[CmdletBinding()]
param(
    [string]$EvidenceDirectory = (Join-Path $env:TEMP 'delivery-e09-regression')
)

$ErrorActionPreference = 'Stop'
$project = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$godot = Get-Command godot -ErrorAction Stop
$dotnet = Get-Command dotnet -ErrorAction Stop
New-Item -ItemType Directory -Force -Path $EvidenceDirectory | Out-Null

$buildLog = Join-Path $EvidenceDirectory 'build.log'
& $dotnet.Source build (Join-Path $project 'Who_sent_this_guy.csproj') --nologo --ignore-failed-sources -p:NuGetAudit=false 2>&1 |
    Tee-Object -FilePath $buildLog
if ($LASTEXITCODE -ne 0) { throw "Build failed. See $buildLog" }

$cases = @(
    @{ Scene='transport_test'; Marker='E09_P1_OK' },
    @{ Scene='cargo_test'; Marker='E02_OK' },
    @{ Scene='gel_test'; Marker='E03_OK' },
    @{ Scene='order_test'; Marker='E04_OK' },
    @{ Scene='economy_test'; Marker='E05_OK' },
    @{ Scene='session_key_test'; Marker='E08_KEYS_OK' },
    @{ Scene='incident_test'; Marker='E06_PHYSICS_OK' },
    @{ Scene='rider_test'; Marker='RIDER_TEST_OK' },
    @{ Scene='rider_protection_test'; Marker='E06_GEL_PROTECTION_OK' },
    @{ Scene='schedule_test'; Marker='E06_SCHEDULE_OK' },
    @{ Scene='recovery_test'; Marker='E07_EMPTY_OK' },
    @{ Scene='loaded_recovery_test'; Marker='E07_LOADED_OK' },
    @{ Scene='checkpoint_test'; Marker='E07_CHECKPOINT_OK' },
    @{ Scene='ramp_stuck_test'; Marker='E07_STUCK_OK' },
    @{ Scene='driving_rollover_test'; Marker='E07_DRIVING_OK' }
)

$failures = [System.Collections.Generic.List[string]]::new()
foreach ($case in $cases) {
    $log = Join-Path $EvidenceDirectory ($case.Scene + '.log')
    & $godot --headless --path $project --fixed-fps 60 --quit-after 39000 --log-file $log ("res://tests/cargo_transport/" + $case.Scene + ".tscn") | Out-Null
    $exitCode = $LASTEXITCODE
    if (!(Test-Path -LiteralPath $log)) {
        $failures.Add($case.Scene + ': log missing')
        continue
    }
    $output = Get-Content -LiteralPath $log
    $errors = @($output | Where-Object { $_ -match '^ERROR:' })
    $matched = @($output | Where-Object { $_ -match ('^' + [regex]::Escape($case.Marker) + '(\s|$)') })
    if ($exitCode -ne 0 -or $errors.Count -gt 0 -or $matched.Count -eq 0) {
        $failures.Add($case.Scene + ': failed, see ' + $log)
        Write-Host ("FAIL " + $case.Scene)
    } else {
        Write-Host ("PASS " + $case.Scene)
    }
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Host $_ }
    throw ("E09 regression failed: " + $failures.Count + ' case(s)')
}
Write-Host 'E09_REGRESSION_OK'
