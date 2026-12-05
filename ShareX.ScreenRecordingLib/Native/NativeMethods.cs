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

using System.Runtime.InteropServices;

namespace ShareX.ScreenRecordingLib.Native;

internal static unsafe partial class NativeMethods
{
    [LibraryImport("ole32.dll")]
    public static partial HRESULT CoInitializeEx(void* reserved, COINIT flags);

    [LibraryImport("ole32.dll")]
    public static partial void CoUninitialize();

    [LibraryImport("d3d11.dll")]
    public static partial HRESULT CreateDirect3D11DeviceFromDXGIDevice(nint device, nint* inspectable);

    [LibraryImport("combase.dll")]
    public static partial HRESULT WindowsCreateString(char* value, uint length, nint* result);

    [LibraryImport("combase.dll")]
    public static partial HRESULT WindowsDeleteString(nint value);

    [LibraryImport("combase.dll")]
    public static partial HRESULT RoGetActivationFactory(nint className, Guid* iid, void** factory);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumDisplayMonitors(nint dc, RECT* clip, delegate* unmanaged[Stdcall]<nint, nint, RECT*, nint, BOOL> callback, nint state);

    [LibraryImport("user32.dll")]
    [SuppressGCTransition]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindow(nint window);

    [LibraryImport("user32.dll")]
    [SuppressGCTransition]
    public static partial nint MonitorFromWindow(nint window, MONITOR_FROM_FLAGS flags);

    [LibraryImport("avrt.dll", EntryPoint = "AvSetMmThreadCharacteristicsW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint AvSetMmThreadCharacteristics(string taskName, ref uint taskIndex);

    [LibraryImport("avrt.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AvRevertMmThreadCharacteristics(nint task);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true)]
    public static partial nint CreateWaitableTimerEx(void* attributes, char* name, uint flags, uint access);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWaitableTimerEx(nint timer, long* dueTime, int period, void* completionRoutine, void* argument, void* wakeContext, uint tolerableDelay);
}
