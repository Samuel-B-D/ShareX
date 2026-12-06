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

using Avalonia.Controls;

namespace ShareX.AvaloniaUI.Integration;

public enum GpuAccelerationMode
{
    /// <summary>The CPU draws the UI until the start is over; then the GPU (<see cref="RenderingPolicy.WarmAsync"/>), kept for <see cref="RenderingPolicy.Linger"/> after the last heavy window closed.</summary>
    Automatic,
    /// <summary>The GPU draws the UI whenever the application runs.</summary>
    Always,
    /// <summary>The CPU always draws the UI.</summary>
    Never
}

/// <summary>
/// Which renderer draws the UI. ShareX sits in the tray almost all the time, where the CPU's software renderer is enough
/// and costs about 100 MB less private memory (and no GPU memory) than ANGLE on Direct3D. The windows that draw a lot (the
/// region capture overlay: full screen, magnifier, dimmed layer; the editors' canvases) take a lease while they are open:
/// the first lease moves the UI to the GPU (<see cref="GpuRenderer"/>), and the UI goes back to the CPU a while after the
/// last one ended, so a series of captures or editing sessions pays for the switch once.
/// </summary>
public static class RenderingPolicy
{
    private static readonly Lock Gate = new();
    private static int _leases;
    private static Timer? _lingerTimer;
    private static GpuAccelerationMode _mode = GpuAccelerationMode.Automatic;
    private static IDisposable? _alwaysLease;

    /// <summary>
    /// How long the GPU is kept after the last heavy window closed. Forever by default: with the UI back on the CPU, the
    /// first region capture after a quiet time drew its first frame in software (about 25 ms against 12 ms on a GPU that
    /// is ready), and the hotkey's overlay must appear on the next frame. The GPU's pages cost almost nothing while
    /// idle, as the memory squeeze gives them back (they fault in again on the next capture).
    /// </summary>
    public static TimeSpan Linger { get; set; } = Timeout.InfiniteTimeSpan;

    private static Task? _switching;

    /// <summary>
    /// Moves the UI to the GPU now (the start is over), so the first capture finds it ready; completes once it is there
    /// (or found not possible). Windows made before the switch keep a first frame that costs about 90 ms: make them after.
    /// </summary>
    public static Task WarmAsync()
    {
        Acquire().Dispose();
        return _switching ?? Task.CompletedTask;
    }

    /// <summary>Raised (on any thread) once the UI went back to the CPU after the linger time: the GPU memory is free.</summary>
    public static event Action? SwitchedToCpu;

    /// <summary>
    /// Whether the UI is on the GPU, or about to be, and will go back to the CPU by itself (Automatic mode): a squeeze of
    /// memory waits for <see cref="SwitchedToCpu"/> then, so that it also gets the GPU's memory back.
    /// </summary>
    public static bool WillLeaveGpu
    {
        get
        {
            lock (Gate)
            {
                return _mode == GpuAccelerationMode.Automatic && Linger != Timeout.InfiniteTimeSpan && (_leases != 0 || GpuRenderer.IsOnGpu || GpuRenderer.IsSwitching);
            }
        }
    }

    /// <summary>The setting. Changing it applies at once (UI thread).</summary>
    public static GpuAccelerationMode Mode
    {
        get => _mode;
        set
        {
            lock (Gate)
            {
                _mode = value;
                _alwaysLease?.Dispose();
                _alwaysLease = null;

                if (value == GpuAccelerationMode.Always)
                {
                    _alwaysLease = Acquire();
                }
                else if (value == GpuAccelerationMode.Never)
                {
                    _ = GpuRenderer.SwitchToCpuAsync();
                }
                else if (_leases == 0)
                {
                    StartLinger();
                }
            }
        }
    }

    /// <summary>Asks for the GPU until the returned lease is disposed (any thread); it is on the GPU once the switch is done.</summary>
    public static IDisposable Acquire()
    {
        lock (Gate)
        {
            _leases++;
            _lingerTimer?.Change(Timeout.Infinite, Timeout.Infinite);

            if (_mode != GpuAccelerationMode.Never)
            {
                Task switching = GpuRenderer.SwitchToGpuAsync();
                if (!switching.IsCompleted)
                {
                    _switching = switching;
                }
            }
        }

        return new Lease();
    }

    /// <summary>Keeps the UI on the GPU while the window is open (from when it opens: a window never shown holds nothing).</summary>
    public static void KeepOnGpuWhileOpen(Window window)
    {
        IDisposable? lease = null;

        void Open()
        {
            lease ??= Acquire();
        }

        window.Opened += (_, _) => Open();
        window.Closed += (_, _) =>
        {
            lease?.Dispose();
            lease = null;
        };

        if (window.IsVisible)
        {
            Open();
        }
    }

    private static void Release()
    {
        lock (Gate)
        {
            if (--_leases == 0)
            {
                StartLinger();
            }
        }
    }

    // Called with the lock held.
    private static void StartLinger()
    {
        if (_mode == GpuAccelerationMode.Always || Linger == Timeout.InfiniteTimeSpan)
        {
            return;
        }

        _lingerTimer ??= new Timer(static _ => _ = LingerEndedAsync());
        _lingerTimer.Change(Linger, Timeout.InfiniteTimeSpan);
    }

    private static async Task LingerEndedAsync()
    {
        lock (Gate)
        {
            if (_leases != 0 || _mode == GpuAccelerationMode.Always)
            {
                return;
            }
        }

        if (GpuRenderer.IsSwitching)
        {
            // The GPU switch the last window asked for is still going on: try again once it is done.
            lock (Gate)
            {
                StartLinger();
            }

            return;
        }

        await GpuRenderer.SwitchToCpuAsync();
        SwitchedToCpu?.Invoke();

        // A window opened while the UI was going back: it asked for the GPU too early to be heard.
        bool wanted;
        lock (Gate)
        {
            wanted = _leases != 0 && _mode != GpuAccelerationMode.Never;
        }

        if (wanted)
        {
            await GpuRenderer.SwitchToGpuAsync();
        }
    }

    private sealed class Lease : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Release();
            }
        }
    }
}
