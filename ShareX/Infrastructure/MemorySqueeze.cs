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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ShareX.AvaloniaUI.Integration;
using ShareX.HelpersLib;
using ShareX.ImageEditor.Integration;
using SkiaSharp;
using System;
using System.Diagnostics;
using System.Runtime;
using System.Threading;
using System.Threading.Tasks;

namespace ShareX;

/// <summary>
/// Gives memory back when ShareX does not need it, without closing anything. Most of what the start touches serves only
/// to start, and a capture, an editor or a settings window leave their garbage and caches behind; ShareX mostly sits
/// in the tray, so after the start and whenever it is idle it collects its whole heap (full, blocking, compacting),
/// lets go of the caches only open windows need, then empties its working set: Windows compresses or drops those
/// pages and ShareX faults back in only what it uses again.
/// <para>
/// Idle means: no window of ShareX shown (all closed or hidden to the tray, or minimized) for <see cref="HiddenDelay"/>,
/// or no window active for <see cref="InactiveDelay"/>; and after a capture or upload task completes and its windows
/// closed. Never while a task or a recording is running, and not while the UI is on the GPU for a region capture or
/// an editor: it waits for the UI's return to the CPU (<see cref="RenderingPolicy.SwitchedToCpu"/>). The delay is a debounce: any window becoming active again
/// restarts the wait, and cancels a squeeze that has not reached its next step. The squeeze runs on a thread pool thread;
/// the garbage collection is blocking for every thread of ShareX while it lasts (logged).
/// </para>
/// <para>Runs on the UI thread, except the squeeze itself.</para>
/// </summary>
internal static class MemorySqueeze
{
    // The settling time after the start (armed once StartupSettled completed: the first frame and the warm-ups are
    // done, so a short quiet period is enough), and the retry time while a task is running.
    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan BusyRetryDelay = TimeSpan.FromSeconds(1);

    // Nothing of ShareX shown (every window hidden to the tray or minimized): the user is gone, but let a closing
    // workflow (a toast, a window about to open) finish.
    private static readonly TimeSpan HiddenDelay = TimeSpan.Zero;

    // Windows shown but none active: ShareX is not in use.
    private static readonly TimeSpan InactiveDelay = TimeSpan.FromSeconds(15);


    private static DispatcherTimer? _timer;
    private static bool _initialized;
    private static bool _startPending;

    // Whether ShareX was squeezed since it was last in use: it is not squeezed again until a window is active again
    // or a task completes.
    private static bool _squeezed;

    private static int _running;
    private static CancellationTokenSource? _cancellation;
    private static Task _work = Task.CompletedTask;

    /// <summary>
    /// Once the start is over (the windows shown and drawn, the hotkeys registered): squeezes once, after a settling
    /// time. UI thread.
    /// </summary>
    internal static void AfterStart()
    {
        if (!_initialized)
        {
            _initialized = true;
            Window.IsActiveProperty.Changed.AddClassHandler<Window>((_, _) => Evaluate());
            Visual.IsVisibleProperty.Changed.AddClassHandler<Window>((_, _) => Evaluate());
            Window.WindowStateProperty.Changed.AddClassHandler<Window>((_, _) => Evaluate());
            // A closed window (a toast, the region capture) is not hidden first: look again once it is gone.
            Window.WindowClosedEvent.AddClassHandler<Window>((_, _) => Dispatcher.UIThread.Post(Evaluate));
            RenderingPolicy.SwitchedToCpu += OnTaskCompleted;
            // The capture window prepared again after a capture (or Escape): trim right away if ShareX is idle.
            ShareX.ScreenCaptureLib.Presentation.RegionCapture.RegionCaptureIntegration.WindowPrepared += () => ScheduleRegrowthCheck(RegrowthChecks);
        }

        _startPending = true;

        // Idle priority: the main window's first frame is drawn before the settling time starts.
        Dispatcher.UIThread.Post(() => Arm(SettleDelay), DispatcherPriority.ApplicationIdle);
    }

    /// <summary>A capture or upload task completed: ShareX may be idle again once its windows close. Any thread.</summary>
    internal static void OnTaskCompleted()
    {
        if (!_initialized)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            _squeezed = false;
            Evaluate();
        });
    }

    private static void Evaluate()
    {
        if (!_initialized || ApplicationLifecycle.IsClosing)
        {
            return;
        }

        GetWindowState(out bool anyShown, out bool anyActive);
        if (anyActive)
        {
            _squeezed = false;
            _timer?.Stop();
            _cancellation?.Cancel();
            return;
        }

        if (_squeezed && !_startPending)
        {
            return;
        }

        Arm(anyShown ? InactiveDelay : HiddenDelay);
    }

    private static void GetWindowState(out bool anyShown, out bool anyActive)
    {
        anyShown = false;
        anyActive = false;
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        foreach (Window window in desktop.Windows)
        {
            if (!window.IsVisible || window.WindowState == Avalonia.Controls.WindowState.Minimized)
            {
                continue;
            }

            // The prewarmed region capture window stays "visible" while DWM cloaks it: it is not on screen.
            if (OperatingSystem.IsWindows() && window.TryGetPlatformHandle()?.Handle is IntPtr handle &&
                NativeMethods.IsWindowCloaked(handle))
            {
                continue;
            }

            anyShown = true;
            if (window.IsActive)
            {
                anyActive = true;
                return;
            }
        }
    }

    private static void Arm(TimeSpan delay)
    {
        if (_timer == null)
        {
            _timer = new DispatcherTimer();
            _timer.Tick += OnTick;
        }

        _timer.Stop();
        _timer.Interval = delay;
        _timer.Start();
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        _timer!.Stop();
        if (ApplicationLifecycle.IsClosing)
        {
            return;
        }

        // Never while a task or a recording runs: look again later.
        if (ScreenRecordManager.IsRecording || TaskManager.IsBusy)
        {
            Arm(BusyRetryDelay);
            return;
        }

        // The switch to the GPU is going on: its memory is not allocated yet.
        if (GpuRenderer.IsSwitching)
        {
            Arm(TimeSpan.FromSeconds(1));
            return;
        }

        // The UI is on the GPU for a region capture or an editor, and goes back to the CPU by itself a while after the
        // last one closed: squeeze then (RenderingPolicy.SwitchedToCpu), once the GPU's memory is free too.
        if (RenderingPolicy.WillLeaveGpu)
        {
            return;
        }

        string reason;
        if (_startPending)
        {
            reason = "after start";
        }
        else
        {
            GetWindowState(out bool anyShown, out bool anyActive);
            if (anyActive)
            {
                return;
            }

            reason = anyShown ? "inactive" : "hidden";
        }

        // The squeeze after the start runs with the main window in use, perhaps: that is not an idle squeeze, so the
        // window going idle later squeezes again.
        GetWindowState(out _, out bool inUse);
        _startPending = false;
        _squeezed = !inUse;
        Start(reason);
    }

    private static void Start(string reason)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0)
        {
            return;
        }

        CancellationTokenSource cancellation = new();
        _cancellation = cancellation;
        _work = Task.Run(() => Squeeze(reason, cancellation.Token));
    }

    private static void Squeeze(string reason, CancellationToken cancellationToken)
    {
        try
        {
            Stopwatch total = Stopwatch.StartNew();
            ProcessMemory.Read(out long workingSetBefore, out long privateBefore);

            // What only open windows need: the editor's rendered emoji, Skia's font and resource caches.
            // Only on the UI thread and with no window shown: purging them while a window draws (one opening just as
            // the squeeze starts) left it white.
            Dispatcher.UIThread.Invoke(() =>
            {
                GetWindowState(out bool anyShown, out bool anyActive);
                if (!anyShown && !anyActive)
                {
                    ImageEditorCaches.Release();
                    SKGraphics.PurgeAllCaches();
                }
            });

            if (cancellationToken.IsCancellationRequested)
            {
                DebugHelper.WriteLine("Memory squeeze ({0}) cancelled: ShareX is in use again.", reason);
                return;
            }

            // Full, blocking and compacting, the large object heap too. Blocks every thread of ShareX while it lasts.
            Stopwatch collection = Stopwatch.StartNew();
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            long collectionMilliseconds = collection.ElapsedMilliseconds;

            if (cancellationToken.IsCancellationRequested)
            {
                DebugHelper.WriteLine("Memory squeeze ({0}) cancelled after the collection ({1} ms): ShareX is in use again.",
                    reason, collectionMilliseconds);
                return;
            }

            ProcessMemory.EmptyWorkingSet();
            ProcessMemory.Read(out long workingSetAfter, out long privateAfter);

            DebugHelper.WriteLine("Memory squeeze ({0}): working set {1} -> {2} MB, private bytes {3} -> {4} MB, collection {5} ms, total {6} ms.",
                reason, ToMegabytes(workingSetBefore), ToMegabytes(workingSetAfter), ToMegabytes(privateBefore),
                ToMegabytes(privateAfter), collectionMilliseconds, total.ElapsedMilliseconds);
        }
        catch (Exception e)
        {
            DebugHelper.WriteException(e);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
            if (!cancellationToken.IsCancellationRequested)
            {
                Dispatcher.UIThread.Post(() => ScheduleRegrowthCheck(RegrowthChecks));
            }
        }
    }

    // Work that runs right after a squeeze (the region capture window prepared again after a capture, the tray menu's
    // clean-up) brings pages back: while ShareX stays idle, trim them again a few times shortly after.
    private const int RegrowthChecks = 6;
    private static readonly TimeSpan RegrowthDelay = TimeSpan.FromSeconds(0.5);
    private const long RegrowthThreshold = 6L * 1024 * 1024;
    private static DispatcherTimer? _regrowthTimer;
    private static int _regrowthLeft;

    private static void ScheduleRegrowthCheck(int checks)
    {
        _regrowthLeft = checks;
        if (_regrowthTimer == null)
        {
            _regrowthTimer = new DispatcherTimer { Interval = RegrowthDelay };
            _regrowthTimer.Tick += OnRegrowthTick;
        }

        _regrowthTimer.Stop();
        _regrowthTimer.Start();
    }

    private static void OnRegrowthTick(object? sender, EventArgs e)
    {
        GetWindowState(out bool anyShown, out bool anyActive);
        if (anyShown || anyActive || ApplicationLifecycle.IsClosing || TaskManager.IsBusy || ScreenRecordManager.IsRecording
            || --_regrowthLeft <= 0)
        {
            _regrowthTimer!.Stop();
        }

        if (anyShown || anyActive || ApplicationLifecycle.IsClosing || TaskManager.IsBusy || ScreenRecordManager.IsRecording)
        {
            return;
        }

        ProcessMemory.Read(out long workingSet, out _);
        if (workingSet > RegrowthThreshold)
        {
            ProcessMemory.EmptyWorkingSet();
            ProcessMemory.Read(out long after, out _);
            DebugHelper.WriteLine("Memory squeeze (regrowth): working set {0} -> {1} MB.", ToMegabytes(workingSet), ToMegabytes(after));
        }
    }

    private static long ToMegabytes(long bytes) => bytes / (1024 * 1024);
}
