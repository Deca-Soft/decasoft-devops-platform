<#
.SYNOPSIS
Runs one heavy command at a time on this machine: whole test suites, clean-archive gates.

.DESCRIPTION
Every agent and session that runs a heavy command goes through this script, so two of them
never fill the CPU and memory at once. Callers wait in line for a machine-wide named mutex.
Windows releases the mutex when its holder dies, so a crashed run never blocks the line.

.EXAMPLE
pwsh -NoProfile -File <main checkout: first entry of git worktree list>/tools/heavy-run/heavy-run.ps1 -Label "DOP-96 CI filter" -Command 'cd C:/x && dotnet test --solution Decasoft.DevOpsPlatform.slnx --filter "TestCategory!=LocalOnly"'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Label,
    [Parameter(Mandatory)][string]$Command,
    [ValidateSet('bash', 'pwsh')][string]$Shell = 'bash',
    [int]$WaitMinutes = 180
)

$ErrorActionPreference = 'Stop'
$stateDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'DevopsApp-heavy-run'
New-Item -ItemType Directory -Force -Path $stateDir | Out-Null
$holderFile = Join-Path $stateDir 'holder.txt'
$logFile = Join-Path $stateDir 'history.log'

function Write-History([string]$text) {
    Add-Content -Path $logFile -Value ("{0:u} | {1}" -f (Get-Date).ToUniversalTime(), $text)
}

$mutex = [System.Threading.Mutex]::new($false, 'Global\DevopsApp-HeavyRun')
$held = $false
$waitStarted = Get-Date
try {
    while (-not $held) {
        try {
            $held = $mutex.WaitOne([TimeSpan]::FromSeconds(60))
        }
        catch [System.Threading.AbandonedMutexException] {
            $held = $true
        }
        if (-not $held) {
            $holder = if (Test-Path $holderFile) { Get-Content -Raw $holderFile } else { 'unknown' }
            $waited = [int]((Get-Date) - $waitStarted).TotalMinutes
            Write-Host "heavy-run: '$Label' waiting ($waited min); running now: $($holder.Trim())"
            if ($waited -ge $WaitMinutes) {
                Write-History "GAVE UP after $waited min: $Label"
                throw "heavy-run: gave up after $WaitMinutes minutes waiting for '$($holder.Trim())'."
            }
        }
    }

    $waitedMinutes = [math]::Round(((Get-Date) - $waitStarted).TotalMinutes, 1)
    Set-Content -Path $holderFile -Value ("{0} (pid {1}, since {2:HH:mm})" -f $Label, $PID, (Get-Date))
    Write-History "START $Label (waited $waitedMinutes min)"
    Write-Host "heavy-run: '$Label' started after waiting $waitedMinutes min."

    $started = Get-Date
    if ($Shell -eq 'bash') {
        $bash = 'C:/Program Files/Git/bin/bash.exe'
        if (-not (Test-Path $bash)) { $bash = 'bash' }
        & $bash -c $Command
    }
    else {
        & pwsh -NoProfile -Command $Command
    }
    $exit = $LASTEXITCODE
    $minutes = [math]::Round(((Get-Date) - $started).TotalMinutes, 1)
    Write-History "END $Label exit $exit after $minutes min"
    Write-Host "heavy-run: '$Label' finished with exit code $exit after $minutes min."
    exit $exit
}
finally {
    if ($held) {
        Remove-Item -Path $holderFile -ErrorAction SilentlyContinue
        $mutex.ReleaseMutex()
    }
    $mutex.Dispose()
}
