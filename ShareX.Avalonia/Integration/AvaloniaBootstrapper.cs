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
using Avalonia.Threading;

namespace ShareX.AvaloniaUI.Integration;

using ShareX.AvaloniaUI.Theming;

public sealed class ShareXAvaloniaApplication : Application
{
    public override void Initialize()
    {
        // The look is a theme DLL (ShareX.Themes.Modern.dll or ShareX.Themes.Legacy.dll beside ShareX.exe), mapped by the thread that
        // reads the settings and joined here, before any control looks a theme up.
        ThemeFile.Create();
        ThemeFile.Mount(this);

        MenuItem.SubmenuOpenedEvent.AddClassHandler<MenuItem>((item, _) => item.Resources["FlyoutThemeMaxWidth"] = double.PositiveInfinity);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        ThemeManager.Refresh();
        base.OnFrameworkInitializationCompleted();
    }
}

public static class AvaloniaBootstrapper
{
    private static readonly object SyncRoot = new();
    private static ClassicDesktopStyleApplicationLifetime? _desktopLifetime;
    private static string[]? _args;
    private static int _shutdownStarted;

    public static void Initialize(string[] args, Func<Task> startup, Action shutdown)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(startup);
        ArgumentNullException.ThrowIfNull(shutdown);

        lock (SyncRoot)
        {
            if (_args != null)
            {
                throw new InvalidOperationException("Avalonia is already initialized.");
            }

            // A message box shown before startup (for example when the personal folder can't be created)
            // already set up Avalonia through EnsureInitialized, so reuse the lifetime it created.
            ClassicDesktopStyleApplicationLifetime desktop = _desktopLifetime ?? Setup();

            Interlocked.Exchange(ref _shutdownStarted, 0);

            desktop.Args = args;
            desktop.Startup += (_, _) => Dispatcher.UIThread.Post(async () => await startup());
            desktop.Exit += (_, _) =>
            {
                Interlocked.Exchange(ref _shutdownStarted, 1);
                shutdown();
            };

            _args = args;
        }
    }

    public static int Run()
    {
        if (_desktopLifetime == null || _args == null)
        {
            throw new InvalidOperationException("Avalonia must be initialized before its application lifetime is started.");
        }

        return _desktopLifetime.Start(_args);
    }

    /// <summary>
    /// Sets up Avalonia if it isn't set up yet, so windows can be shown before <see cref="Initialize"/> is called
    /// or from a host that owns its own message loop.
    /// </summary>
    public static void EnsureInitialized()
    {
        if (Application.Current != null)
        {
            return;
        }

        lock (SyncRoot)
        {
            if (Application.Current == null)
            {
                Setup();
            }
        }
    }

    private static ClassicDesktopStyleApplicationLifetime Setup()
    {
        if (Application.Current != null)
        {
            throw new InvalidOperationException("Avalonia is already initialized.");
        }

        ClassicDesktopStyleApplicationLifetime desktop = new()
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };

        BuildAvaloniaApp().SetupWithLifetime(desktop);
        _desktopLifetime = desktop;
        return desktop;
    }

    public static void Shutdown()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
        {
            return;
        }

        void ShutdownCore()
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown();
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            ShutdownCore();
        }
        else
        {
            Dispatcher.UIThread.Post(ShutdownCore);
        }
    }

    private static AppBuilder BuildAvaloniaApp()
    {
        // Windows only: no platform detection (which also carries the other platforms' backends), and the text shaper
        // is named instead of found. The UI starts on the CPU (RenderingPolicy moves it to the GPU while a heavy window is
        // open). Windows are made with a redirection bitmap, which both the CPU and the GPU draw to (GpuRenderer switches
        // between them while running; the other composition modes need the GPU from a window's creation), and
        // transparent windows (the region capture overlay) get their alpha from it.
        AppBuilder builder = AppBuilder.Configure<ShareXAvaloniaApplication>()
            .UseWin32()
            .UseSkia()
            .UseHarfBuzz()
            .With(new Win32PlatformOptions
            {
                RenderingMode = [Win32RenderingMode.Software],
                CompositionMode = [Win32CompositionMode.RedirectionSurface]
            })
            .With(new SkiaOptions
            {
                // Opacity is applied to each drawn primitive instead of through a save layer: no offscreen buffer per
                // translucent control (the overlay's dim layer, toolbars, the magnifier).
                UseOpacitySaveLayer = false
            });

#if DEBUG
        builder = builder.LogToTrace();
#endif

        return builder;
    }
}
