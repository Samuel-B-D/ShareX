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

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ShareX;

/// <summary>Win32 queries used only by display diagnostics. Every call tolerates missing entry points on older Windows.</summary>
internal static partial class DisplayDiagnosticsNative
{
    internal const int MDT_EFFECTIVE_DPI = 0;
    internal const int MDT_ANGULAR_DPI = 1;
    internal const int MDT_RAW_DPI = 2;

    internal const int SM_XVIRTUALSCREEN = 76;
    internal const int SM_YVIRTUALSCREEN = 77;
    internal const int SM_CXVIRTUALSCREEN = 78;
    internal const int SM_CYVIRTUALSCREEN = 79;
    internal const int SM_CMONITORS = 80;
    internal const int SM_SAMEDISPLAYFORMAT = 81;

    private const int ENUM_CURRENT_SETTINGS = -1;
    private const uint MONITORINFOF_PRIMARY = 1;
    private const uint MONITOR_DEFAULTTONULL = 0;
    private const uint ABM_GETSTATE = 4;
    private const uint ABM_GETTASKBARPOS = 5;
    private const int ABS_AUTOHIDE = 1;
    private const int DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x1;

    internal sealed class NativeMonitor
    {
        public IntPtr Handle { get; init; }
        public string DeviceName { get; init; } = string.Empty;
        public Rectangle Bounds { get; init; }
        public Rectangle WorkingArea { get; init; }
        public bool Primary { get; init; }
    }

    internal sealed class DisplayMode
    {
        public int Width { get; init; }
        public int Height { get; init; }
        public Point Position { get; init; }
        public int BitsPerPixel { get; init; }
        public int Frequency { get; init; }
        /// <summary>DMDO_DEFAULT, DMDO_90, DMDO_180 or DMDO_270 as 0 to 3.</summary>
        public int Orientation { get; init; }
    }

    internal sealed class DisplayDevice
    {
        public string DeviceName { get; init; } = string.Empty;
        public string DeviceString { get; init; } = string.Empty;
        public string DeviceKey { get; init; } = string.Empty;
        public string DeviceId { get; init; } = string.Empty;
    }

    internal static List<NativeMonitor> EnumerateMonitors()
    {
        List<NativeMonitor> monitors = new();

        bool Callback(IntPtr monitor, IntPtr hdc, ref NativeRect rect, IntPtr data)
        {
            MonitorInfoEx info = new() { Size = Unsafe.SizeOf<MonitorInfoEx>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                monitors.Add(new NativeMonitor
                {
                    Handle = monitor,
                    DeviceName = info.GetDeviceName(),
                    Bounds = info.Monitor.ToRectangle(),
                    WorkingArea = info.WorkArea.ToRectangle(),
                    Primary = (info.Flags & MONITORINFOF_PRIMARY) != 0
                });
            }

            return true;
        }

        MonitorEnumProc callback = Callback;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return monitors;
    }

    internal static Point? GetDpiForMonitor(IntPtr monitor, int dpiType)
    {
        try
        {
            return GetDpiForMonitorNative(monitor, dpiType, out uint x, out uint y) == 0 ? new Point((int)x, (int)y) : null;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The scale Windows display settings shows for the monitor, such as 150.</summary>
    internal static int? GetScaleFactorForMonitor(IntPtr monitor)
    {
        try
        {
            return GetScaleFactorForMonitorNative(monitor, out int scale) == 0 ? scale : null;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    internal static DisplayMode? GetCurrentDisplayMode(string deviceName)
    {
        DevMode mode = new() { Size = (ushort)Unsafe.SizeOf<DevMode>() };
        if (!EnumDisplaySettingsEx(deviceName, ENUM_CURRENT_SETTINGS, ref mode, 0))
        {
            return null;
        }

        return new DisplayMode
        {
            Width = (int)mode.PelsWidth,
            Height = (int)mode.PelsHeight,
            Position = new Point(mode.PositionX, mode.PositionY),
            BitsPerPixel = (int)mode.BitsPerPel,
            Frequency = (int)mode.DisplayFrequency,
            Orientation = (int)mode.DisplayOrientation
        };
    }

    /// <summary>The graphics adapter driving a GDI source such as \\.\DISPLAY1, and the monitor attached to it.</summary>
    internal static (DisplayDevice? Adapter, DisplayDevice? Monitor) GetDisplayDevices(string deviceName)
    {
        DisplayDevice? adapter = null;

        for (uint i = 0; ; i++)
        {
            DisplayDeviceNative device = CreateDisplayDevice();
            if (!EnumDisplayDevices(null, i, ref device, 0))
            {
                break;
            }

            if (string.Equals(device.GetDeviceName(), deviceName, StringComparison.OrdinalIgnoreCase))
            {
                adapter = ToDisplayDevice(device);
                break;
            }
        }

        DisplayDevice? monitor = null;
        DisplayDeviceNative monitorDevice = CreateDisplayDevice();
        if (EnumDisplayDevices(deviceName, 0, ref monitorDevice, 0))
        {
            monitor = ToDisplayDevice(monitorDevice);
        }

        return (adapter, monitor);
    }

    /// <summary>Every adapter attached to the desktop, once each, by name.</summary>
    internal static List<DisplayDevice> GetAttachedAdapters()
    {
        List<DisplayDevice> adapters = new();

        for (uint i = 0; ; i++)
        {
            DisplayDeviceNative device = CreateDisplayDevice();
            if (!EnumDisplayDevices(null, i, ref device, 0))
            {
                break;
            }

            if ((device.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0)
            {
                adapters.Add(ToDisplayDevice(device));
            }
        }

        return adapters;
    }

    internal static string GetProcessDpiAwareness()
    {
        try
        {
            IntPtr context = GetThreadDpiAwarenessContext();
            string name;

            if (AreDpiAwarenessContextsEqual(context, new IntPtr(-4)))
            {
                name = "Per-monitor v2";
            }
            else if (AreDpiAwarenessContextsEqual(context, new IntPtr(-5)))
            {
                name = "Unaware (GDI scaled)";
            }
            else
            {
                name = GetAwarenessFromDpiAwarenessContext(context) switch
                {
                    0 => "Unaware",
                    1 => "System aware",
                    2 => "Per-monitor v1",
                    _ => "Unknown"
                };
            }

            if (GetProcessDpiAwarenessNative(IntPtr.Zero, out int processAwareness) == 0)
            {
                string process = processAwareness switch
                {
                    0 => "unaware",
                    1 => "system aware",
                    2 => "per-monitor aware",
                    _ => processAwareness.ToString()
                };
                name += $" (process: {process})";
            }

            return name;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return "Unknown (API not available)";
        }
    }

    internal static uint? GetDpiForSystem()
    {
        try
        {
            return GetDpiForSystemNative();
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    internal static uint? GetDpiForWindow(IntPtr window)
    {
        try
        {
            uint dpi = GetDpiForWindowNative(window);
            return dpi > 0 ? dpi : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    internal static Point? GetCursorPosition()
    {
        return GetCursorPos(out NativePoint point) ? new Point(point.X, point.Y) : null;
    }

    internal static Point? GetPhysicalCursorPosition()
    {
        try
        {
            return GetPhysicalCursorPos(out NativePoint point) ? new Point(point.X, point.Y) : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    internal static IntPtr MonitorFromPoint(Point point) =>
        MonitorFromPointNative(new NativePoint { X = point.X, Y = point.Y }, MONITOR_DEFAULTTONULL);

    internal static Rectangle? GetWindowBounds(IntPtr window) =>
        GetWindowRect(window, out NativeRect rect) ? rect.ToRectangle() : null;

    /// <summary>The main taskbar: its edge (0 left, 1 top, 2 right, 3 bottom), bounds and auto-hide state.</summary>
    internal static (int Edge, Rectangle Bounds, bool AutoHide)? GetTaskbar()
    {
        AppBarData data = new() { Size = Marshal.SizeOf<AppBarData>() };
        if (SHAppBarMessage(ABM_GETTASKBARPOS, ref data) == IntPtr.Zero)
        {
            return null;
        }

        AppBarData stateData = new() { Size = Marshal.SizeOf<AppBarData>() };
        bool autoHide = ((int)SHAppBarMessage(ABM_GETSTATE, ref stateData) & ABS_AUTOHIDE) != 0;
        return (data.Edge, data.Rect.ToRectangle(), autoHide);
    }

    /// <summary>Bounds of the taskbars Windows shows on secondary monitors.</summary>
    internal static List<Rectangle> GetSecondaryTaskbars()
    {
        List<Rectangle> taskbars = new();
        IntPtr window = IntPtr.Zero;

        while ((window = FindWindowEx(IntPtr.Zero, window, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            if (IsWindowVisible(window) && GetWindowRect(window, out NativeRect rect))
            {
                taskbars.Add(rect.ToRectangle());
            }
        }

        return taskbars;
    }

    internal static int GetSystemMetric(int index) => GetSystemMetrics(index);

    private static DisplayDeviceNative CreateDisplayDevice() => new()
    {
        Size = Unsafe.SizeOf<DisplayDeviceNative>()
    };

    private static DisplayDevice ToDisplayDevice(DisplayDeviceNative device) => new()
    {
        DeviceName = device.GetDeviceName(),
        DeviceString = device.GetDeviceString(),
        DeviceId = device.GetDeviceId(),
        DeviceKey = device.GetDeviceKey()
    };

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref NativeRect rect, IntPtr data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [SuppressGCTransition]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [LibraryImport("shcore.dll", EntryPoint = "GetDpiForMonitor")]
    private static partial int GetDpiForMonitorNative(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [LibraryImport("shcore.dll", EntryPoint = "GetScaleFactorForMonitor")]
    private static partial int GetScaleFactorForMonitorNative(IntPtr monitor, out int scale);

    [LibraryImport("shcore.dll", EntryPoint = "GetProcessDpiAwareness")]
    private static partial int GetProcessDpiAwarenessNative(IntPtr process, out int awareness);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsExW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplaySettingsEx(string deviceName, int modeNumber, ref DevMode mode, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayDevices(string? device, uint deviceIndex, ref DisplayDeviceNative displayDevice, uint flags);

    [LibraryImport("user32.dll")]
    [SuppressGCTransition]
    private static partial IntPtr GetThreadDpiAwarenessContext();

    [LibraryImport("user32.dll")]
    [SuppressGCTransition]
    private static partial int GetAwarenessFromDpiAwarenessContext(IntPtr context);

    [LibraryImport("user32.dll")]
    [SuppressGCTransition]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AreDpiAwarenessContextsEqual(IntPtr contextA, IntPtr contextB);

    [LibraryImport("user32.dll", EntryPoint = "GetDpiForSystem")]
    [SuppressGCTransition]
    private static partial uint GetDpiForSystemNative();

    [LibraryImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    [SuppressGCTransition]
    private static partial uint GetDpiForWindowNative(IntPtr window);

    [LibraryImport("user32.dll")]
    [SuppressGCTransition]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    [SuppressGCTransition]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out NativePoint point);

    [LibraryImport("user32.dll")]
    [SuppressGCTransition]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPhysicalCursorPos(out NativePoint point);

    [LibraryImport("user32.dll", EntryPoint = "MonitorFromPoint")]
    [SuppressGCTransition]
    private static partial IntPtr MonitorFromPointNative(NativePoint point, uint flags);

    [LibraryImport("user32.dll")]
    [SuppressGCTransition]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr window, out NativeRect rect);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string? windowName);

    [LibraryImport("user32.dll")]
    [SuppressGCTransition]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr window);

    [LibraryImport("shell32.dll")]
    private static partial IntPtr SHAppBarMessage(uint message, ref AppBarData data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    // The name buffers are inline UTF-16 arrays so these structs stay blittable for source generated P/Invokes.
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct MonitorInfoEx
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;

        private fixed char deviceName[32];

        public readonly string GetDeviceName()
        {
            fixed (char* buffer = deviceName)
            {
                return new string(buffer);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DisplayDeviceNative
    {
        public int Size;

        private fixed char deviceName[32];

        public readonly string GetDeviceName()
        {
            fixed (char* buffer = deviceName)
            {
                return new string(buffer);
            }
        }

        private fixed char deviceString[128];

        public readonly string GetDeviceString()
        {
            fixed (char* buffer = deviceString)
            {
                return new string(buffer);
            }
        }

        public int StateFlags;

        private fixed char deviceId[128];

        public readonly string GetDeviceId()
        {
            fixed (char* buffer = deviceId)
            {
                return new string(buffer);
            }
        }

        private fixed char deviceKey[128];

        public readonly string GetDeviceKey()
        {
            fixed (char* buffer = deviceKey)
            {
                return new string(buffer);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DevMode
    {
        private fixed char deviceName[32];
        public ushort SpecVersion;
        public ushort DriverVersion;
        public ushort Size;
        public ushort DriverExtra;
        public uint Fields;
        public int PositionX;
        public int PositionY;
        public uint DisplayOrientation;
        public uint DisplayFixedOutput;
        public short Color;
        public short Duplex;
        public short YResolution;
        public short TTOption;
        public short Collate;

        private fixed char formName[32];
        public ushort LogPixels;
        public uint BitsPerPel;
        public uint PelsWidth;
        public uint PelsHeight;
        public uint DisplayFlags;
        public uint DisplayFrequency;
        public uint ICMMethod;
        public uint ICMIntent;
        public uint MediaType;
        public uint DitherType;
        public uint Reserved1;
        public uint Reserved2;
        public uint PanningWidth;
        public uint PanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int Size;
        public IntPtr Window;
        public uint CallbackMessage;
        public int Edge;
        public NativeRect Rect;
        public IntPtr LParam;
    }
}
