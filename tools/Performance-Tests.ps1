<#
.SYNOPSIS
    ShareX's resource test: publishes ShareX (NativeAOT, Release), runs `ShareX.exe -benchmark` several times and checks
    the average of each measurement against the limits in benchmark.limits. Fails (exit code 1) when one is exceeded.

.DESCRIPTION
    Each run is the real application on a throwaway profile (a new folder under %TEMP%, deleted by the run): its tray
    icon, its main window (shown but cloaked with DWMWA_CLOAK, so it never appears on the screen and never takes the
    foreground), the screen capture and region capture prewarming, as a normal start does; except for what would reach
    outside the run: no global hotkey is registered, no file type is registered, no update check, no start screen. The
    run measures once the process is idle (its CPU time did not move for a short while: no fixed sleep), writes a JSON
    report and exits. See ShareX/Infrastructure/Benchmark.cs.

    It never touches another ShareX: the runs start with -multi semantics (no single instance mutex or pipe), use no
    shared folder, and only the processes this script started are ever stopped (a hung run, after 90 seconds).

    The time limits follow the machine: once, after the warm-up, the script times a fixed amount of CPU, memory and disk
    work in its own process (performance-tests/Calibration.cs; nothing of it in ShareX), and each limit is a flat cost
    plus a compute part scaled by the CPU's time against the reference machine's and an I/O part scaled by the memory's
    and the disk's (benchmark.limits: `StartupMs=110*cpu + 30*io + 40`). A machine slowed down (clock held low, on
    battery) gets limits as much higher, so a test fails on ShareX's work, not on the machine's state.

    The result, for automation, needs no parsing of the output: the exit code (0 within the limits, or no limits given;
    1 a limit exceeded; 2 the test failed: the build, a run, or the script itself), and with -Report a JSON file.

.PARAMETER Runs
    How many benchmark runs (5 by default), after a first one not counted (a cold start: the antivirus scans the new
    exe, its files are not cached).

.PARAMETER Exe
    A ShareX.exe to test instead of publishing one.

.PARAMETER Limits
    The limits file (benchmark.limits at the repository's root by default); an empty string only reports.

.PARAMETER Report
    A JSON file to write the result to: { "result": "passed" | "exceeded" | "failed", "exitCode", "message", "runs",
    "calibration": { "CpuMs", "MemoryMs", "DiskMs" }, "factors": { "cpu", "io" }, "measures": [ { "name", "average",
    "min", "max", "limit" (on this machine now; null: none), "limitFormula" (as benchmark.limits gives it), "exceeded" } ] }
    (no measures when failed).

.EXAMPLE
    ./tools/Performance-Tests.ps1
    ./tools/Performance-Tests.ps1 -Runs 3
    ./tools/Performance-Tests.ps1 -Exe path\to\ShareX.exe -Limits ''
    ./tools/Performance-Tests.ps1 -Report result.json; if ($LASTEXITCODE -ne 0) { ... }
#>
param(
    [ValidateRange(1, 100)]
    [int] $Runs = 5,
    [string] $Exe = '',
    [string] $Limits = (Join-Path (Split-Path $PSScriptRoot) 'benchmark.limits'),
    [string] $Report = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) ('sharex-resources-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $work | Out-Null

# Ends the test: the result line, the report (with -Report), and the exit code (0 passed, 1 exceeded, 2 failed).
function Complete-Test([int] $ExitCode, [string] $Message, [object[]] $Measures = @()) {
    Write-Host "Result: $Message"
    if ($Report -ne '') {
        [ordered]@{
            result = @('passed', 'exceeded', 'failed')[$ExitCode]
            exitCode = $ExitCode
            message = $Message
            runs = $Runs
            calibration = $script:calibration
            factors = [ordered]@{ cpu = $script:cpuFactor; io = $script:ioFactor }
            measures = @($Measures)
        } | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 $Report
    }

    exit $ExitCode
}

# One run of `ShareX.exe -benchmark <report>`, waited for; only this process is ever stopped (after 90 s). Returns the
# report (null: none was written) and the exit code.
function Invoke-Benchmark([string] $File, [string] $ReportFile, [string] $Log) {
    $process = Start-Process $File -ArgumentList '-benchmark', "`"$ReportFile`"" -PassThru -WindowStyle Hidden
    $null = $process.Handle # Keeps the exit code readable after the process ends.
    if (-not $process.WaitForExit(90000)) {
        $process.Kill($true)
        $process.WaitForExit()
        return [pscustomobject]@{ Report = $null; ExitCode = 2; Text = 'timed out after 90 s' }
    }

    $report = if (Test-Path $ReportFile) { Get-Content $ReportFile -Raw | ConvertFrom-Json } else { $null }
    return [pscustomobject]@{ Report = $report; ExitCode = $process.ExitCode; Text = '' }
}

try {
    if ($Exe -eq '') {
        # Published to a folder of its own (bin\Release may hold a ShareX.exe in use), kept between runs: a publish
        # nothing changed since is skipped (no source newer than its ShareX.exe), and a build is incremental.
        Write-Host 'Publishing ShareX (Release, NativeAOT)...' -NoNewline
        $output = Join-Path $root 'bin\performance-tests'
        $publish = Join-Path $output 'publish'
        $Exe = Join-Path $publish 'ShareX.exe'

        # The sources: every file the build reads; not the outputs, the documentation, the tools or the packaging.
        $skip = '\\(bin|obj|\.git|\.vs|\.idea|\.github|\.agents|\.claude|tools|Licenses|Scripts|ShareX\.Setup|ShareX\.Steam)\\'
        $sourcesTime = (Get-ChildItem $root -Recurse -File -Force |
            Where-Object { $_.FullName -notmatch $skip -and $_.Extension -ne '.md' -and $_.Name -ne 'benchmark.limits' } |
            Measure-Object LastWriteTimeUtc -Maximum).Maximum
        if ((Test-Path $Exe) -and (Get-Item $Exe).LastWriteTimeUtc -gt $sourcesTime) {
            Write-Host ' up to date'
        }
        else {
            # Emptied first: a file an older publish left would count in the folder's size.
            Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue
            $log = Join-Path $work 'publish.txt'
            & dotnet publish (Join-Path $root 'ShareX\ShareX.csproj') -c Release -p:Platform=x64 -o $publish *> $log
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path $Exe)) {
                Write-Host ' failed'
                Get-Content $log -ErrorAction SilentlyContinue | Select-String 'error' | Select-Object -First 10 | ForEach-Object { Write-Host $_ }
                Complete-Test 2 'the build failed'
            }

            Write-Host ' done'

            # Marked as made now: an incremental publish that found nothing to do keeps the old ShareX.exe (and its time).
            (Get-Item $Exe).LastWriteTimeUtc = [datetime]::UtcNow

            # A moment for the machine to settle after the build (compiler servers, the linker).
            Start-Sleep -Seconds 3
        }
    }

    $Exe = (Resolve-Path $Exe).Path

    # A first run, not counted: a new ShareX.exe's first start is a cold one, seconds longer than the next ones.
    Write-Host 'Running the benchmark...' -NoNewline
    $warmup = Invoke-Benchmark $Exe (Join-Path $work 'warmup.json') ''
    if ($warmup.ExitCode -eq 2 -or $null -eq $warmup.Report) {
        Write-Host ' failed'
        Write-Host ($warmup.Text + ($warmup.Report | Out-String))
        Complete-Test 2 'the warm-up run failed'
    }

    # The machine's speed, once, after the warm-up (the state the runs find it in): a fixed amount of CPU, memory and
    # disk work timed in this script's own process (performance-tests/Calibration.cs; nothing of it in ShareX). The time
    # limits scale with it (below).
    if (-not ('ShareXCalibration' -as [type])) {
        Add-Type -Path (Join-Path $PSScriptRoot 'performance-tests\Calibration.cs') -CompilerOptions '-unsafe'
    }

    $result = [ShareXCalibration]::Run($work)
    $calibration = [pscustomobject]@{ CpuMs = $result[0]; MemoryMs = $result[1]; DiskMs = $result[2] }

    $reports = @()
    for ($run = 1; $run -le $Runs; ++$run) {
        $one = Invoke-Benchmark $Exe (Join-Path $work "run$run.json") ''
        if ($one.ExitCode -eq 2 -or $null -eq $one.Report) {
            Write-Host ' failed'
            Write-Host ($one.Text + ($one.Report | Out-String))
            Complete-Test 2 "run $run/$Runs failed"
        }

        $reports += $one.Report
    }

    Write-Host ' done'

    # The sizes: of ShareX.exe, and of everything published with it (a published folder only: not with -Exe in a build's).
    $folder = Split-Path $Exe
    $sizes = [ordered]@{
        ExeMB = (Get-Item $Exe).Length / 1MB
        FolderMB = (Get-ChildItem $folder -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
    }

    # The limits: Name=value lines, # for comments. A value is a sum of terms: a flat cost (a number), and for a time, a
    # compute part (n*cpu) and an I/O part (n*io), each scaled by the machine's speed now against the reference machine's
    # (the Calibration* lines: what the calibration measured there). cpu is the CPU work's time over the reference's;
    # io the mean of the memory's and the disk's. On the reference machine in its usual state both are about 1, and the
    # limit is the sum of its terms.
    $invariant = [Globalization.CultureInfo]::InvariantCulture
    $limitTerms = @{}
    $references = @{}
    if ($Limits -ne '') {
        foreach ($line in Get-Content $Limits) {
            $content = ($line -split '#')[0].Trim()
            if ($content -notmatch '^([^=]+)=(.+)$') {
                continue
            }

            $name = $Matches[1].Trim()
            $text = $Matches[2].Trim()
            if ($name -like 'Calibration*') {
                $references[$name.Substring('Calibration'.Length)] = [double]::Parse($text, $invariant)
                continue
            }

            $terms = @{ Cpu = 0.0; Io = 0.0; Flat = 0.0; Text = $text }
            foreach ($term in $text -split '\+') {
                $term = $term.Trim()
                if ($term -match '^([0-9.]+)\s*\*\s*(cpu|io)$') {
                    $terms[$(if ($Matches[2] -eq 'cpu') { 'Cpu' } else { 'Io' })] += [double]::Parse($Matches[1], $invariant)
                }
                elseif ($term -match '^[0-9.]+$') {
                    $terms.Flat += [double]::Parse($term, $invariant)
                }
                else {
                    throw "benchmark.limits: $name has a term that is not a number, n*cpu or n*io: '$term'"
                }
            }

            $limitTerms[$name] = $terms
        }
    }

    # The machine's speed against the reference's (1 when the limits give no reference for it).
    function Get-Factor([string] $Measure) {
        $reference = $references[$Measure]
        if ($reference -gt 0 -and $calibration.$Measure -gt 0) { $calibration.$Measure / $reference } else { 1.0 }
    }

    $cpuFactor = Get-Factor 'CpuMs'
    $ioFactor = ((Get-Factor 'MemoryMs') + (Get-Factor 'DiskMs')) / 2
    Write-Host ''
    Write-Host ('Calibration: CPU {0:0.0} ms, memory {1:0.0} ms, disk {2:0.0} ms; against the reference: cpu x{3:0.00}, io x{4:0.00}' -f `
            $calibration.CpuMs, $calibration.MemoryMs, $calibration.DiskMs, $cpuFactor, $ioFactor)

    $limitValues = @{}
    foreach ($name in $limitTerms.Keys) {
        $terms = $limitTerms[$name]
        $limitValues[$name] = $terms.Cpu * $cpuFactor + $terms.Io * $ioFactor + $terms.Flat
    }

    $exceeded = $false
    $measures = @()
    Write-Host ''
    Write-Host ('{0,-18}{1,10}{2,10}{3,10}{4,12}' -f 'Measure', 'average', 'min', 'max', 'limit')

    # Every measure the runs reported (their order), then the sizes. The run's setup (the window's size and scaling) is
    # shown last and not limited.
    $rows = [ordered]@{}
    foreach ($name in @($reports[0].PSObject.Properties.Name)) {
        $rows[$name] = @($reports | ForEach-Object { [double]$_.$name } | Sort-Object)
    }

    foreach ($name in $sizes.Keys) {
        $rows[$name] = @([double]$sizes[$name])
    }

    foreach ($name in $rows.Keys) {
        $values = $rows[$name]
        $average = ($values | Measure-Object -Average).Average
        $limit = $limitValues[$name]
        $over = $null -ne $limit -and $average -gt $limit
        $exceeded = $exceeded -or $over
        $measures += [pscustomobject]@{ name = $name; average = $average; min = $values[0]; max = $values[-1]; limit = $limit; limitFormula = $limitTerms[$name].Text; exceeded = $over }
        $limitText = if ($null -ne $limit) { $limit.ToString('0.0', $invariant) } else { '-' }
        Write-Host ('{0,-18}{1,10:0.0}{2,10:0.0}{3,10:0.0}{4,12}{5}' -f $name, $average, $values[0], $values[-1], $limitText, $(if ($over) { '   EXCEEDED' } else { '' }))
    }

    Write-Host ''
    if ($exceeded) {
        Complete-Test 1 "limits exceeded (average of $Runs runs)" $measures
    }

    Complete-Test 0 $(if ($limitValues.Count -gt 0) { "within the limits (average of $Runs runs)" } else { "no limits given ($Runs runs)" }) $measures
}
catch {
    # Anything unexpected (a missing file, a ShareX.exe that does not start): a failure, not a limit exceeded.
    Write-Host ''
    Write-Host "Error: $($_.Exception.Message)"
    Complete-Test 2 'the test failed'
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
