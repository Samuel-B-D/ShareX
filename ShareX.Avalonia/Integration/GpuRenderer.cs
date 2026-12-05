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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Egl;
using Avalonia.Platform;
using Avalonia.Platform.Surfaces;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.Win32;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using WindowSurfaceInfo = Avalonia.OpenGL.Egl.EglGlPlatformSurface.IEglWindowGlPlatformSurfaceInfo;

namespace ShareX.AvaloniaUI.Integration;

/// <summary>
/// ShareX's UI is drawn by Avalonia on the CPU (Skia's software renderer) from the start and moves to the GPU (Skia on
/// ANGLE on Direct3D 11) only while something heavy is on screen, then back: Direct3D's device, ANGLE's display and its
/// frame buffers cost tens of MB of private memory and about 100 MB of shared GPU memory that a tray application does not
/// need while idle.
/// <para>
/// Avalonia picks its renderer once, at start (Win32PlatformOptions.RenderingMode), and cannot change it. This changes it
/// through Avalonia 12.2's internals, reached with [UnsafeAccessor] (no reflection, so NativeAOT keeps them): ANGLE's
/// graphics are made on a thread of their own (mostly loading ANGLE); on the UI thread they become the platform's (windows
/// made from then on get a GL surface) and each open window gets its GL surface; then one job on the render thread, between
/// two frames, swaps the compositor's graphics, drops every window's render target and draws the frame again, whole, on
/// the new renderer. A window keeps showing its last frame until the new one is presented, so no frame is skipped. Windows
/// are made with a redirection bitmap (Win32CompositionMode.RedirectionSurface), which both renderers draw to: Avalonia's
/// other composition modes need the GPU from a window's creation.
/// </para>
/// <para>
/// When any of those internals is not as expected (another Avalonia version) or ANGLE is not available, the UI stays
/// on the CPU and <see cref="Log"/> says why.
/// </para>
/// </summary>
public static class GpuRenderer
{
    // 0: on the CPU; 1: switching; 2: on the GPU.
    private static int _state;

    // Avalonia's ANGLE graphics once made; kept (the platform's from then on, even back on the CPU).
    private static IPlatformGraphics? _angle;

    // Set when the internals turned out not to match: no later attempt is made.
    private static volatile bool _unavailable;

    /// <summary>Where messages go (set by the application, which owns the log).</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>The file ANGLE's compiled shaders are kept in; none: they are compiled at each start.</summary>
    public static string? ShaderCachePath { get; set; }

    /// <summary>Whether a switch is going on.</summary>
    public static bool IsSwitching => Volatile.Read(ref _state) == 1;

    /// <summary>Saves the shaders compiled since the last save (at exit).</summary>
    public static void FlushShaderCache() => ShaderCache.Flush();

    /// <summary>Whether the UI is drawn on the GPU now.</summary>
    public static bool IsOnGpu => Volatile.Read(ref _state) == 2;

    /// <summary>
    /// Moves the UI to the GPU. Completes once it is drawn there, or once it was found not to be possible (the UI stays on
    /// the CPU).
    /// </summary>
    public static Task SwitchToGpuAsync() =>
        Volatile.Read(ref _state) != 0 || _unavailable
            ? Task.CompletedTask
            // On a thread of its own: making ANGLE's display and Direct3D's device blocks it for tens of milliseconds.
            : Task.Factory.StartNew(SwitchToGpuCoreAsync, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    /// <summary>Moves the UI back to the CPU and lets the GPU frame buffers go. Completes once it is done.</summary>
    public static Task SwitchToCpuAsync() => Volatile.Read(ref _state) != 2 ? Task.CompletedTask : SwitchToCpuCoreAsync();

    private static async Task SwitchToGpuCoreAsync()
    {
        if (Interlocked.CompareExchange(ref _state, 1, 0) != 0)
        {
            return;
        }

        long start = Stopwatch.GetTimestamp();

        try
        {
            // ANGLE's display and Direct3D's device, off the UI thread.
            _angle ??= CreateAngle(null, new AngleOptions());

            if (_angle == null || _angle.GetType().Name != "D3D11AngleWin32PlatformGraphics")
            {
                _unavailable = true;
                Volatile.Write(ref _state, 0);
                Log?.Invoke("GPU renderer: ANGLE on Direct3D 11 is not available, the UI stays on the CPU.");
                return;
            }

            IPlatformGraphics graphics = _angle;
            bool switched = await Dispatcher.UIThread.InvokeAsync(() => SwapAsync(graphics));
            Volatile.Write(ref _state, switched ? 2 : 0);
            Log?.Invoke(switched
                ? $"GPU renderer: the UI is drawn on the GPU ({Stopwatch.GetElapsedTime(start).TotalMilliseconds:0} ms)."
                : "GPU renderer: the switch failed, the UI stays on the CPU.");
        }
        catch (Exception ex)
        {
            // Avalonia's internals not as expected (another version), or ANGLE failing: the CPU stays.
            _unavailable = true;
            Volatile.Write(ref _state, 0);
            Log?.Invoke("GPU renderer: the UI stays on the CPU: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static async Task SwitchToCpuCoreAsync()
    {
        if (Interlocked.CompareExchange(ref _state, 1, 2) != 2)
        {
            return;
        }

        try
        {
            bool switched = await Dispatcher.UIThread.InvokeAsync(() => SwapAsync(null));
            Volatile.Write(ref _state, switched ? 0 : 2);
            Log?.Invoke(switched ? "GPU renderer: the UI is drawn on the CPU." : "GPU renderer: going back to the CPU failed.");
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _state, 2);
            Log?.Invoke("GPU renderer: going back to the CPU failed: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    // On the UI thread, with no wait before the render thread's job (no window is made in between): the platform's
    // graphics (for the windows to come), the open windows' GL surfaces, then the swap on the render thread. Null: back to
    // the CPU. Whether it was done.
    private static async Task<bool> SwapAsync(IPlatformGraphics? graphics)
    {
        if (Compositor.TryGetDefaultCompositor() is not { } compositor)
        {
            return false;
        }

        AvaloniaLocator locator = GetLocator(null);

        if (graphics != null)
        {
            BindToSelf(locator, graphics);

            if (graphics is IPlatformGraphicsOpenGlContextFactory factory)
            {
                BindToSelf(locator, factory);
            }

            if (!string.IsNullOrEmpty(ShaderCachePath))
            {
                ShaderCache.Install(ShaderCachePath, graphics, Log);
            }

            foreach (Window window in Windows())
            {
                if (window.PlatformImpl is WindowSurfaceInfo info && GlSurface(info) == null)
                {
                    GlSurface(info) = new EglGlPlatformSurface(info);
                }
            }
        }

        // On the render thread, between two frames: the compositor's graphics swapped, its context and every window's
        // render target dropped, the frame drawn again whole (the new context made here first, so a failure puts the old
        // renderer back before any window draws).
        bool done = false;
        object server = GetServer(compositor);

        await InvokeServerJobAsync(compositor, () =>
        {
            object manager = GetRenderInterface(server);
            IPlatformGraphics? before = Graphics(manager);
            Graphics(manager) = graphics;
            ResetAllGpuResources(server);

            try
            {
                EnsureValidBackendContext(manager);
                done = true;
            }
            catch (Exception ex)
            {
                Log?.Invoke("GPU renderer: the new renderer did not start: " + ex.Message);
                Graphics(manager) = before;
                ResetAllGpuResources(server);
            }

            InvalidateAllCompositionTargets(server);
        }, false);

        if (!done)
        {
            return false;
        }

        // The software frame buffers, once the GPU draws: freed at once instead of held beside the GPU's (made again if
        // the CPU ever draws again). Back on the CPU the platform's graphics stay: windows keep a GL surface, unused.
        if (graphics != null)
        {
            foreach (Window window in Windows())
            {
                if (window.PlatformImpl is WindowSurfaceInfo impl)
                {
                    foreach (IPlatformRenderSurface surface in GetSurfaces(impl))
                    {
                        if (surface is IFramebufferPlatformSurface and IDisposable disposable)
                        {
                            disposable.Dispose();
                        }
                    }
                }
            }
        }

        // Done once the new renderer drew what the swap asked for: the windows' frames, whole.
        await compositor.RequestCompositionBatchCommitAsync().Rendered;
        return true;
    }

    // The application's windows (a popup open at the switch, which Avalonia does not list there, keeps its renderer until it
    // is opened again: a new one gets its surface from the platform).
    private static IReadOnlyList<Window> Windows() =>
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop ? desktop.Windows : [];

    // ---- Avalonia's internals (12.2.0) ----------------------------------------------------------------------------------

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "TryCreate")]
    private static extern IPlatformGraphics? CreateAngle(
        [UnsafeAccessorType("Avalonia.Win32.OpenGl.Angle.AngleWin32PlatformGraphicsFactory, Avalonia.Win32")] object? owner, AngleOptions? options);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "get_CurrentMutable")]
    internal static extern AvaloniaLocator GetLocator(AvaloniaLocator? unused);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "BindToSelf")]
    private static extern AvaloniaLocator BindToSelf<T>(AvaloniaLocator locator, T constant);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_glSurface")]
    private static extern ref IPlatformRenderSurface? GlSurface(
        [UnsafeAccessorType("Avalonia.Win32.WindowImpl, Avalonia.Win32")] object window);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Surfaces")]
    private static extern IPlatformRenderSurface[] GetSurfaces(
        [UnsafeAccessorType("Avalonia.Win32.WindowImpl, Avalonia.Win32")] object window);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Server")]
    [return: UnsafeAccessorType("Avalonia.Rendering.Composition.Server.ServerCompositor, Avalonia.Base")]
    private static extern object GetServer(Compositor compositor);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InvokeServerJobAsync")]
    private static extern Task InvokeServerJobAsync(Compositor compositor, Action job, bool postTarget);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_RenderInterface")]
    [return: UnsafeAccessorType("Avalonia.Rendering.PlatformRenderInterfaceContextManager, Avalonia.Base")]
    private static extern object GetRenderInterface(
        [UnsafeAccessorType("Avalonia.Rendering.Composition.Server.ServerCompositor, Avalonia.Base")] object server);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ResetAllGpuResources")]
    private static extern void ResetAllGpuResources(
        [UnsafeAccessorType("Avalonia.Rendering.Composition.Server.ServerCompositor, Avalonia.Base")] object server);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InvalidateAllCompositionTargets")]
    private static extern void InvalidateAllCompositionTargets(
        [UnsafeAccessorType("Avalonia.Rendering.Composition.Server.ServerCompositor, Avalonia.Base")] object server);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_graphics")]
    private static extern ref IPlatformGraphics? Graphics(
        [UnsafeAccessorType("Avalonia.Rendering.PlatformRenderInterfaceContextManager, Avalonia.Base")] object manager);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "EnsureValidBackendContext")]
    private static extern void EnsureValidBackendContext(
        [UnsafeAccessorType("Avalonia.Rendering.PlatformRenderInterfaceContextManager, Avalonia.Base")] object manager);
}
