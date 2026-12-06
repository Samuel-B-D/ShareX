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

using Avalonia.Threading;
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
        StartupOptions.BeginDetectAdmin();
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

        // The settings' saves still running on the thread pool end before the process does.
        PendingWrites.WaitAll();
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

        StartupOptions.SilentRun = ApplicationCommandLine.IsCommandPresent("silent", "s") || ApplicationCommandLine.HasTaskCommand;
#if MicrosoftStore
        StartupOptions.SilentRun = StartupOptions.SilentRun || AppInstance.GetActivatedEventArgs()?.Kind == ActivationKind.StartupTask;
#endif
        StartupOptions.IgnoreHotkeyWarning = ApplicationCommandLine.IsCommandPresent("NoHotkeys");

        // What the start is not over without (StartupSettled): the sequence below, and the main window's warm-up.
        StartupSettled.Expect("start sequence");
        StartupSettled.Expect("region capture warm-up");

        // The registry's file types, off the start's path (the process waits for it at its end, like for the files' writes).
        if (!Benchmark.IsActive)
        {
            PendingWrites.Add(Task.Run(FileTypeRegistration.RegisterMissingExtensions));
        }

        ApplicationDiagnostics.WriteStartupFlags();

        // The settings are read on a thread of their own while Avalonia starts on this one (joined below).
        SettingManager.BeginLoadInitialSettings();
        StartupTrace.Mark("settings thread started");

        GpuRenderer.Log = DebugHelper.WriteLine;
        GpuRenderer.ShaderCachePath = StartupOptions.Sandbox ? null : AppPaths.ShaderCacheFilePath;

        DebugHelper.WriteLine("Avalonia application initializing.");
        AvaloniaBootstrapper.Initialize(args, StartApplicationAsync, ApplicationLifecycle.OnAvaloniaStopped);
        ApplicationDiagnostics.InitializeAvalonia();
        StartupTrace.Mark("Avalonia set up");

        SettingManager.WaitInitialSettings();
        StartupTrace.Mark("settings joined");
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

    /// <summary>Region capture window shown cloaked ahead of time, so the overlay appears immediately on the hotkey.</summary>
    private static void PrepareRegionCaptureWindow()
    {
        ShareX.ScreenCaptureLib.Presentation.RegionCapture.RegionCaptureIntegration.PrepareWindow(() =>
            ApplicationState.DefaultTaskSettings is TaskSettings settings
                ? new ShareX.ScreenCaptureLib.Presentation.RegionCapture.RegionCapturePrewarmOptions(
                    settings.CaptureSettings.RegionCaptureOptions,
                    settings.ToolsSettings.ImageEditorOptions,
                    !settings.AdvancedSettings.RegionCaptureDisableAnnotation)
                : null);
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
        StartupTrace.Mark("image editor styles added, fast capture prepared");

        if (ApplicationState.Settings.ShowStartScreen && !StartupOptions.Sandbox && !ApplicationCommandLine.HasTaskCommand)
        {
            DebugHelper.WriteLine("Start screen opening.");
            StartScreenWindow startScreen = new();
            await startScreen.ShowAsync();
            DebugHelper.WriteLine("Start screen closed.");
        }

        DebugHelper.WriteLine("Hotkey host init started.");
        MainForm hotkeyHost = new();
        StartupTrace.Mark("hotkey host and tray icon created");
        ApplicationLifecycle.AttachHost(hotkeyHost);
        hotkeyHost.Initialize();
        StartupTrace.Mark("hotkey host window ready");

        await ApplicationSettingsRuntime.InitializeAsync(hotkeyHost);
        StartupTrace.Mark("hotkeys registered");

        bool showMainWindow = !(StartupOptions.SilentRun || ApplicationState.Settings.SilentRun) ||
            !ApplicationState.Settings.ShowTray;
        // The benchmark's window is never shown (cloaked, out of sight), so it has no first frame to wait for.
        if (showMainWindow && !Benchmark.IsActive)
        {
            StartupSettled.Expect("main window first frame");
        }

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
        StartupSettled.Done("start sequence");

        // Once the whole start settled (first frame, region capture warm-up), not at a fixed time after this point:
        // the UI moves to the GPU, so the first capture draws on a renderer that is ready (on the CPU its first frame
        // costs about 25 ms, on the GPU about 17 ms after the squeeze); the region capture window is made after the
        // switch (made before it, its first frame costs about 90 ms); then the memory is squeezed.
        _ = StartupSettled.Completed.ContinueWith(_ => Dispatcher.UIThread.Post(async () =>
        {
            await RenderingPolicy.WarmAsync();
            PrepareRegionCaptureWindow();
            MemorySqueeze.AfterStart();
        }), TaskScheduler.Default);
    }
}
