#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

#nullable enable

using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using ShareX.HelpersLib;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace ShareX;

/// <summary>
/// The resource benchmark, <c>ShareX.exe -benchmark report.json</c> (run by tools/Performance-Tests.ps1): the real
/// application on a throwaway profile, with its real tray icon and main window, but out of sight (the window is cloaked,
/// out of the taskbar and never activated), and without anything that would reach outside the run: no global hotkey
/// registered, no file type registered, no update check, no start screen. Once the tray icon is added and the window's
/// first frame presented, it waits until the process is idle (its CPU time does not move for a short while), measures,
/// writes the report (a flat JSON object of numbers) and exits with 0, or with 2 when the start never settled.
/// </summary>
internal static class Benchmark
{
    // DWMWA_CLOAK: the window is shown and drawn, but never composed on the screen.
    private const int DwmwaCloak = 13;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    // Idle: the process used less than QuietCpuMilliseconds of CPU during each of two intervals in a row.
    private static readonly TimeSpan SettleInterval = TimeSpan.FromMilliseconds(300);
    private const double QuietCpuMilliseconds = 3;
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(30);

    private static string? _reportPath;
    private static string? _profile;
    private static double _mainMs;
    private static double? _trayMs;
    private static double? _windowMs;
    private static bool _windowPrepared;
    private static bool _finished;

    internal static bool IsActive { get; private set; }

    /// <summary>Reads the command line (after it is parsed); when it asks for the benchmark, sets the throwaway profile up.</summary>
    internal static void Configure()
    {
        if (!ApplicationCommandLine.IsCommandPresent("benchmark"))
        {
            return;
        }

        IsActive = true;
        _mainMs = Uptime();
        _reportPath = Path.GetFullPath(ApplicationCommandLine.GetParameter("benchmark") is { Length: > 0 } path ? path : "benchmark.json");
        _profile = Path.Combine(Path.GetTempPath(), "ShareX-benchmark-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        WindowsTrayIcon.IconAdded += OnTrayIconAdded;
    }

    /// <summary>The profile's folder, thrown away by <see cref="CleanUp"/>.</summary>
    internal static string ProfileFolder => _profile ?? throw new InvalidOperationException("The benchmark is not active.");

    /// <summary>The settings a run starts with: a profile of its own that reaches nothing outside, whatever the defaults are.</summary>
    internal static void ApplySettings(ApplicationConfig settings)
    {
        settings.ShowStartScreen = false;
        settings.ShowIconPackPrompt = false;
        settings.AutoCheckUpdate = false;
        settings.ShowTray = true;
        settings.SilentRun = false;
    }

    /// <summary>The application is starting (UI thread): the run is given a time to finish.</summary>
    internal static void Start()
    {
        DispatcherTimer.RunOnce(() => Finish("the start did not settle in " + Timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture) + " s"), Timeout);
    }

    /// <summary>
    /// The main window is about to be shown (UI thread): cloaked, out of the taskbar and not activated. False: it could
    /// not be cloaked, and must not be shown.
    /// </summary>
    internal static bool PrepareWindow(Window window)
    {
        if (_windowPrepared)
        {
            return true;
        }

        int cloak = 1;

        if (window.TryGetPlatformHandle() is not { } handle ||
            NativeMethods.DwmSetWindowAttribute(handle.Handle, DwmwaCloak, ref cloak, sizeof(int)) < 0)
        {
            Finish("the main window could not be cloaked");
            return false;
        }

        _windowPrepared = true;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Opened += OnWindowOpened;
        return true;
    }

    /// <summary>The run's profile is thrown away, once the process is done with it.</summary>
    internal static void CleanUp()
    {
        if (!IsActive || _profile == null)
        {
            return;
        }

        try
        {
            Directory.Delete(_profile, true);
        }
        catch
        {
        }
    }

    private static void OnTrayIconAdded()
    {
        _trayMs ??= Uptime();
    }

    private static async void OnWindowOpened(object? sender, EventArgs e)
    {
        try
        {
            if (sender is not Window window || ElementComposition.GetElementVisual(window)?.Compositor is not { } compositor)
            {
                Finish("the main window has no compositor");
                return;
            }

            // The first frame the compositor renders and presents with the window's content.
            await compositor.RequestCompositionBatchCommitAsync().Rendered;
            _windowMs ??= Uptime();

            // The tray icon is added while the host starts, before or after the window's first frame.
            for (Stopwatch wait = Stopwatch.StartNew(); _trayMs == null && wait.Elapsed < Timeout; await Task.Delay(20))
            {
            }

            if (_trayMs == null)
            {
                Finish("the tray icon was never added");
                return;
            }

            Finish(await SettleAsync() ? null : "the process never became idle");
        }
        catch (Exception ex)
        {
            Finish(ex.ToString());
        }
    }

    private static async Task<bool> SettleAsync()
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        double last = CpuMilliseconds();
        int quiet = 0;

        while (elapsed.Elapsed < SettleTimeout)
        {
            await Task.Delay(SettleInterval);
            double cpu = CpuMilliseconds();
            quiet = cpu - last < QuietCpuMilliseconds ? quiet + 1 : 0;
            last = cpu;

            if (quiet >= 2)
            {
                return true;
            }
        }

        return false;
    }

    private static double Uptime()
    {
        using Process process = Process.GetCurrentProcess();
        return (DateTime.Now - process.StartTime).TotalMilliseconds;
    }

    private static double CpuMilliseconds()
    {
        using Process process = Process.GetCurrentProcess();
        return process.TotalProcessorTime.TotalMilliseconds;
    }

    private static void Finish(string? failure)
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        StringBuilder json = new("{");

        if (failure == null)
        {
            using Process process = Process.GetCurrentProcess();
            Add(json, "MainMs", _mainMs);
            Add(json, "TrayMs", _trayMs ?? 0);
            Add(json, "StartupMs", _windowMs ?? 0);
            Add(json, "SettleMs", (DateTime.Now - process.StartTime).TotalMilliseconds);
            Add(json, "CpuMs", process.TotalProcessorTime.TotalMilliseconds);
            Add(json, "WorkingSetMB", process.WorkingSet64 / 1048576.0);
            Add(json, "PrivateMB", process.PrivateMemorySize64 / 1048576.0);
            Add(json, "PeakWorkingSetMB", process.PeakWorkingSet64 / 1048576.0);
            Add(json, "Threads", process.Threads.Count);
            Add(json, "Handles", process.HandleCount);
        }
        else
        {
            json.Append("\"failure\":\"").Append(failure.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
                .Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)).Append('"');
            Environment.ExitCode = 2;
        }

        json.Append('}');
        File.WriteAllText(_reportPath!, json.ToString());
        ApplicationLifecycle.Exit();
    }

    private static void Add(StringBuilder json, string name, double value)
    {
        json.Append(json.Length > 1 ? "," : string.Empty)
            .Append(CultureInfo.InvariantCulture, $"\"{name}\":{value.ToString("0.###", CultureInfo.InvariantCulture)}");
    }
}
