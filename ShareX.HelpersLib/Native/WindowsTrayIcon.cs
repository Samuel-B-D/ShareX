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

using SkiaSharp;
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ShareX.HelpersLib;

/// <summary>Windows notification-area transport with all mouse buttons preserved.</summary>
public sealed partial class WindowsTrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 107;
    private readonly IHotkeyHost host;
    private readonly uint taskbarCreated;
    private IntPtr icon;
    private string toolTipText;
    private bool visible, added;
    public event Action<InputMouseButton> MouseDown, MouseUp;

    /// <summary>The icon was added to the notification area (also again after Explorer restarts); for the resource benchmark.</summary>
    public static event Action IconAdded;

    public WindowsTrayIcon(IHotkeyHost host)
    {
        this.host = host;
        taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        host.NativeMessageReceived += OnMessage;
    }

    public bool Visible
    {
        get => visible;
        set { visible = value; Update(); }
    }

    public string ToolTipText
    {
        get => toolTipText;
        set { toolTipText = value.Truncate(63); Update(); }
    }

    public static TimeSpan DoubleClickTime => TimeSpan.FromMilliseconds(GetDoubleClickTime());

    public void SetIcon(byte[] bytes)
    {
        int size = NativeMethods.GetSystemMetrics(SystemMetric.SM_CXSMICON);
        // The icon file has a frame of exactly this size (16, 32, 48 or 256 pixels): Windows makes the icon from its bytes as
        // they are. Decoding the frame with Skia, scaling it and encoding it as PNG again costs milliseconds of the start.
        byte[] frame = FindIconFrame(bytes, size);
        IntPtr replacement;
        if (frame != null)
        {
            replacement = CreateIconFromResourceEx(frame, (uint)frame.Length, true, 0x30000, size, size, 0);
        }
        else
        {
            // No frame of this size (a display scale of 125% or 150%): the nearest larger one, scaled with Skia's filter.
            using SKBitmap bitmap = SkiaImageHelpers.DecodeIcon(bytes, size);
            using MemoryStream stream = new();
            bitmap.Save(stream, SKEncodedImageFormat.Png);
            byte[] png = stream.ToArray();
            replacement = CreateIconFromResourceEx(png, (uint)png.Length, true, 0x30000, size, size, 0);
        }

        if (replacement == IntPtr.Zero) throw new Win32Exception();
        IntPtr previous = icon;
        icon = replacement;
        Update();
        if (previous != IntPtr.Zero) NativeMethods.DestroyIcon(previous);
    }

    /// <summary>The image data (PNG, or DIB) of the frame of an .ico file that is exactly <paramref name="size"/> pixels wide, or null.</summary>
    private static byte[] FindIconFrame(byte[] icon, int size)
    {
        const int headerSize = 6, entrySize = 16;
        if (icon.Length < headerSize) return null;
        int count = BitConverter.ToUInt16(icon, 4);
        for (int i = 0; i < count && headerSize + (i + 1) * entrySize <= icon.Length; i++)
        {
            int entry = headerSize + i * entrySize;
            int width = icon[entry] == 0 ? 256 : icon[entry];
            int height = icon[entry + 1] == 0 ? 256 : icon[entry + 1];
            if (width != size || height != size) continue;
            int length = BitConverter.ToInt32(icon, entry + 8);
            int offset = BitConverter.ToInt32(icon, entry + 12);
            if (length <= 0 || offset < 0 || offset + length > icon.Length) return null;
            return icon.AsSpan(offset, length).ToArray();
        }
        return null;
    }

    private void Update()
    {
        if (!visible && !added) return;
        NotifyIconData data = new()
        {
            Size = (uint)Unsafe.SizeOf<NotifyIconData>(),
            Window = host.Handle,
            Id = 1,
            Flags = 1 | 2 | 4, // NIF_MESSAGE | NIF_ICON | NIF_TIP
            CallbackMessage = CallbackMessage,
            Icon = icon,
        };
        data.SetToolTip(toolTipText);
        if (!visible)
        {
            ShellNotifyIcon(2, ref data); // NIM_DELETE
            added = false;
        }
        else if (icon != IntPtr.Zero)
        {
            bool wasAdded = added;
            added = ShellNotifyIcon(added ? 1u : 0u, ref data); // NIM_MODIFY / NIM_ADD
            if (!added) DebugHelper.WriteLine("Unable to update the Windows tray icon.");
            else if (!wasAdded) IconAdded?.Invoke();
        }
    }

    private void OnMessage(object sender, NativeWindowMessageEventArgs message)
    {
        if ((uint)message.Message == taskbarCreated) { added = false; Update(); return; }
        if (message.Message != CallbackMessage || message.WParam.ToInt64() != 1) return;
        int mouseMessage = (int)message.LParam.ToInt64();
        InputMouseButton button = mouseMessage switch
        {
            0x201 or 0x202 or 0x203 => InputMouseButton.Left,
            0x204 or 0x205 or 0x206 => InputMouseButton.Right,
            0x207 or 0x208 or 0x209 => InputMouseButton.Middle,
            _ => InputMouseButton.None
        };
        if (mouseMessage is 0x201 or 0x203 or 0x204 or 0x206 or 0x207 or 0x209) MouseDown?.Invoke(button);
        if (mouseMessage is 0x202 or 0x205 or 0x208) MouseUp?.Invoke(button);
        message.Handled = true;
    }

    public void Dispose()
    {
        Visible = false;
        host.NativeMessageReceived -= OnMessage;
        if (icon != IntPtr.Zero) NativeMethods.DestroyIcon(icon);
        icon = IntPtr.Zero;
    }

    // Blittable: the text fields are inline UTF-16 buffers so the struct can go through a source generated P/Invoke.
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct NotifyIconData
    {
        public uint Size;
        public IntPtr Window;
        public uint Id, Flags, CallbackMessage;
        public IntPtr Icon;
        private fixed char toolTip[128];
        public uint State, StateMask;
        private fixed char info[256];
        public uint Version;
        private fixed char infoTitle[64];
        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;

        public void SetToolTip(string text)
        {
            fixed (char* destination = toolTip)
            {
                // Keep one character for the terminating null.
                ReadOnlySpan<char> source = text.AsSpan(0, Math.Min(text?.Length ?? 0, 127));
                source.CopyTo(new Span<char>(destination, 128));
                destination[source.Length] = '\0';
            }
        }
    }

    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShellNotifyIcon(uint message, ref NotifyIconData data);
    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessage(string message);
    [LibraryImport("user32.dll")]
    private static partial uint GetDoubleClickTime();
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr CreateIconFromResourceEx(byte[] bits, uint size, [MarshalAs(UnmanagedType.Bool)] bool icon, uint version, int width, int height, uint flags);
}
