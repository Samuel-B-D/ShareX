# Tools

## Resource test

`./tools/Performance-Tests.ps1` (PowerShell 7, run it directly) measures what a start of ShareX costs and fails when it
costs more than `benchmark.limits` allows, so every optimization is measured and the next regression is caught.

It publishes ShareX (Release, x64, NativeAOT) to `bin\performance-tests\publish` (skipped when no source is newer than the
published `ShareX.exe`; the build is incremental), runs `ShareX.exe -benchmark <report.json>` once to warm up (a cold
start, not counted), calibrates the machine, then runs it 5 times (`-Runs`) and checks the average of each measure.

```powershell
./tools/Performance-Tests.ps1                              # publish, test, check the limits
./tools/Performance-Tests.ps1 -Runs 7 -Report result.json  # a JSON report; read $LASTEXITCODE
./tools/Performance-Tests.ps1 -Exe path\to\ShareX.exe -Limits ''   # test a given exe, only report
```

Exit code: 0 within the limits (or no limits given), 1 a limit exceeded, 2 the test failed (build, a run, the script).

### What a run is

The real application: tray icon, main window, screen capture and region capture prewarming, on a throwaway profile (a
folder under `%TEMP%`, deleted at exit). The main window is shown but cloaked (`DWMWA_CLOAK`), out of the taskbar and
never activated, so it never appears nor takes the foreground. Nothing reaches outside the run, so a ShareX you use
meanwhile is left alone (the run never takes part in the single instance protocol; the script only ever stops the
process it started, and only after 90 seconds): no global hotkey is registered, no file type is registered, no update
check, no start screen, no cleanup of the temp folder. The run measures once the process is idle (its CPU time moved
less than 3 ms in each of two 300 ms intervals in a row; no fixed sleep), writes the report and exits. The code is
`ShareX/Infrastructure/Benchmark.cs`.

| Measure | What |
|---|---|
| `ExeMB`, `FolderMB` | Size of `ShareX.exe`, and of everything published with it (measured by the script) |
| `TrayMs` | Process start to the tray icon added |
| `StartupMs` | Process start to the main window's first frame rendered and presented |
| `SettleMs` | Process start to idle (informative) |
| `CpuMs` | CPU time used (user and kernel) from the start until idle |
| `WorkingSetMB`, `PrivateMB`, `PeakWorkingSetMB` | Memory once idle, and the peak so far |
| `MainMs`, `Threads`, `Handles` | The system's share before `Main` (informative), threads and handles once idle (informative) |

Not measured: the region capture overlay's open latency. Showing it uncloaks a full screen window and activates it (the
foreground changes), and feeding it a fixed screenshot goes through the same path, so it cannot run on a user's screen
without interfering; the overlay's window is prewarmed at startup, so its memory and CPU are in the numbers above.

### Limits

`benchmark.limits` holds one limit per measure. A time limit is a flat cost plus a compute part and an I/O part,
`StartupMs=110*cpu + 30*io + 40`: `cpu` is how long the script's calibration (a fixed CPU work, a chain of dependent
reads and a copy through 64 MB, a 32 MB file read past the cache; `tools/performance-tests/Calibration.cs`, nothing of it
in ShareX) takes on this machine now over the reference machine's (the `Calibration*` lines), and `io` the mean of the
memory's and the disk's. A machine held at a low clock, or on battery, gets limits as much higher. Raise a limit only on
purpose, and say why in the commit.
