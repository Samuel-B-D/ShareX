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

using ShareX.AvaloniaUI.Integration;
using ShareX.HelpersLib;
using ShareX.ImageEditor.Integration;
using System;
using System.Diagnostics;
using System.Threading.Tasks;

#if MicrosoftStore
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
#endif

namespace ShareX;

internal static class Program
{
    private static Stopwatch _startTimer = null!;

    [STAThread]
    private static void Main(string[] args)
    {
        StartupTrace.Begin();
        ApplicationDiagnostics.Initialize();
        _startTimer = Stopwatch.StartNew();
        ApplicationCommandLine.Initialize(args);
        Benchmark.Configure();

#if STEAM
        if (ApplicationCommandLine.TryHandleUninstall())
        {
            return;
        }
#endif

        SystemOptions.UpdateSystemOptions();
        PersonalPathManager.Initialize();
        DebugHelper.Init(AppPaths.LogsFilePath);
        StartupTrace.Mark("paths and log ready");

        StartupOptions.IsAdmin = Helpers.IsAdministrator();
        // The benchmark never takes part in the single instance protocol: it must not reach a ShareX the user runs.
        StartupOptions.MultiInstance = Benchmark.IsActive || ApplicationCommandLine.IsCommandPresent("multi", "m");

        using (SingleInstanceManager singleInstanceManager = new(
            ApplicationInfo.MutexName, ApplicationInfo.PipeName, !StartupOptions.MultiInstance, args))
        {
            StartupTrace.Mark("single instance checked");
            if (!singleInstanceManager.IsSingleInstance || singleInstanceManager.IsFirstInstance)
            {
                singleInstanceManager.ArgumentsReceived += SingleInstanceCommandRouter.ArgumentsReceived;
                Run(args);
            }
        }

        ApplicationLifecycle.RestartIfRequested();
        DebugHelper.Flush();
        Benchmark.CleanUp();
    }

    private static void Run(string[] args)
    {
        DebugHelper.WriteLine("ShareX starting.");
        DebugHelper.WriteLine("Version: " + ApplicationInfo.VersionText);
        DebugHelper.WriteLine("Build: " + ApplicationInfo.Build);
        DebugHelper.WriteLine("Command line: " + Environment.CommandLine);
        DebugHelper.WriteLine("Personal path: " + AppPaths.PersonalFolder);
        if (!string.IsNullOrEmpty(PersonalPathManager.DetectionMethod))
        {
            DebugHelper.WriteLine("Personal path detection method: " + PersonalPathManager.DetectionMethod);
        }
        DebugHelper.WriteLine("Operating system: " + Helpers.GetOperatingSystemProductName(true));
        DebugHelper.WriteLine(".NET version: " + Environment.Version);
        DebugHelper.WriteLine("Running as elevated process: " + StartupOptions.IsAdmin);

        StartupOptions.SilentRun = ApplicationCommandLine.IsCommandPresent("silent", "s");
#if MicrosoftStore
        StartupOptions.SilentRun = StartupOptions.SilentRun || AppInstance.GetActivatedEventArgs()?.Kind == ActivationKind.StartupTask;
#endif
        StartupOptions.IgnoreHotkeyWarning = ApplicationCommandLine.IsCommandPresent("NoHotkeys");

        PersonalPathManager.CreateApplicationFolders();
        if (!Benchmark.IsActive)
        {
            FileTypeRegistration.RegisterMissingExtensions();
        }

        ApplicationDiagnostics.WriteStartupFlags();
        StartupTrace.Mark("folders and file types ready");

        GpuRenderer.Log = DebugHelper.WriteLine;
        GpuRenderer.ShaderCachePath = StartupOptions.Sandbox ? null : AppPaths.ShaderCacheFilePath;

        DebugHelper.WriteLine("Avalonia application initializing.");
        AvaloniaBootstrapper.Initialize(args, StartApplicationAsync, ApplicationLifecycle.OnAvaloniaStopped);
        ApplicationDiagnostics.InitializeAvalonia();
        StartupTrace.Mark("Avalonia set up");

        SettingManager.LoadInitialSettings();
        StartupTrace.Mark("application config loaded");
        if (Benchmark.IsActive)
        {
            Benchmark.ApplySettings(ApplicationState.Settings);
        }

        ApplicationState.UpdateManager = new ShareXUpdateManager();
        LanguageHelper.ChangeLanguage(ApplicationState.Settings.Language);

        if (!Benchmark.IsActive)
        {
            CleanupManager.CleanupAsync();
        }

        StartupTrace.Mark("settings, language and update manager ready");

        DebugHelper.WriteLine("Avalonia application starting.");
        AvaloniaBootstrapper.Run();
        GpuRenderer.FlushShaderCache();

        ApplicationLifecycle.CloseSequence();
    }

    private static async Task StartApplicationAsync()
    {
        StartupTrace.Mark("Avalonia started");
        if (Benchmark.IsActive)
        {
            Benchmark.Start();
        }

        if (int.TryParse(Environment.GetEnvironmentVariable("SHAREX_GPU_LINGER"), out int lingerSeconds))
        {
            RenderingPolicy.Linger = TimeSpan.FromSeconds(lingerSeconds);
        }

        // SHAREX_RENDERER (Software, Gpu, Auto) overrides the setting, for measurements and diagnostics.
        RenderingPolicy.Mode = Environment.GetEnvironmentVariable("SHAREX_RENDERER") switch
        {
            "Software" => GpuAccelerationMode.Never,
            "Gpu" => GpuAccelerationMode.Always,
            "Auto" => GpuAccelerationMode.Automatic,
            _ => ApplicationState.Settings.GpuAcceleration
        };

        ImageEditorIntegration.Initialize();
        // Create the Direct3D devices used by the fast screen capture path off the UI thread.
        ShareX.ScreenCaptureLib.Screenshot.WarmupFastCapture();
        // Region capture window shown cloaked ahead of time, so the overlay appears immediately on the hotkey.
        ShareX.ScreenCaptureLib.Presentation.RegionCapture.RegionCaptureIntegration.PrepareWindow(() =>
            ApplicationState.DefaultTaskSettings is TaskSettings settings
                ? new ShareX.ScreenCaptureLib.Presentation.RegionCapture.RegionCapturePrewarmOptions(
                    settings.CaptureSettings.RegionCaptureOptions,
                    settings.ToolsSettings.ImageEditorOptions,
                    !settings.AdvancedSettings.RegionCaptureDisableAnnotation)
                : null);

        if (ApplicationState.Settings.ShowStartScreen && !StartupOptions.Sandbox)
        {
            DebugHelper.WriteLine("Start screen opening.");
            StartScreenWindow startScreen = new();
            await startScreen.ShowAsync();
            DebugHelper.WriteLine("Start screen closed.");
        }

        DebugHelper.WriteLine("Hotkey host init started.");
        MainForm hotkeyHost = new();
        ApplicationLifecycle.AttachHost(hotkeyHost);
        hotkeyHost.Initialize();
        StartupTrace.Mark("hotkey host and tray icon ready");

        await ApplicationSettingsRuntime.InitializeAsync(hotkeyHost);
        StartupTrace.Mark("hotkeys registered");

        bool showMainWindow = !(StartupOptions.SilentRun || ApplicationState.Settings.SilentRun) ||
            !ApplicationState.Settings.ShowTray;
        MainWindowIntegration.Initialize(hotkeyHost.TrayIconService, showMainWindow);
        SingleInstanceCommandRouter.MarkReady();

        ShareX.Tools.MouseHighlighterManager.ActivateOnStartup(
            ApplicationState.DefaultTaskSettings.ToolsSettings.MouseHighlighterOptions);

        if (showMainWindow)
        {
            MainWindowIntegration.Activate();
        }

        IconPackPromptWindow.ShowOnceWithMainWindow();
        StartupTrace.Mark("main window shown");

        DebugHelper.WriteLine("Startup time: {0} ms", _startTimer.ElapsedMilliseconds);
        await ApplicationCommandLine.ExecuteInitialAsync();

        if (ApplicationState.Settings.ActionsToolbarRunAtStartup)
        {
            TaskHelpers.OpenActionsToolbar();
        }

        DebugHelper.WriteLine("Hotkey host init finished.");
        StartupTrace.Mark("start settled");
        StartupTrace.WriteSummary();
    }
}
