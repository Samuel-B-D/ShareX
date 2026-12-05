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

using Avalonia.OpenGL.Egl;
using Avalonia.Platform;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ShareX.AvaloniaUI.Integration;

/// <summary>
/// ANGLE's compiled shaders kept on disk (EGL_ANDROID_blob_cache), so the GPU renderer does not compile them (HLSL, with
/// D3DCompiler) each time it starts. Avalonia does not set the cache and creates ANGLE's display on its render thread, so
/// <see cref="Install"/> wraps the <c>eglCreateContext</c> Avalonia calls (reached through its internals) to give each
/// display the cache before its first context. When those internals change, the cache is simply not installed and
/// shaders compile as before.
/// </summary>
internal static unsafe class ShaderCache
{
    // What the cache may hold (the renderer's shaders are about 70 KB): when new shaders would go beyond it, the old ones
    // (from another driver or version, probably) are dropped.
    private const int MaxBytes = 4 * 1024 * 1024;

    // Shaders compile in a burst while the first frames are drawn: saved once none came for this long.
    private const int SaveDelayMilliseconds = 3000;

    private static readonly byte[] Magic = "SXSHDR1\n"u8.ToArray();
    private static readonly Dictionary<string, byte[]> Entries = new(StringComparer.Ordinal);
    private static readonly HashSet<nint> Displays = [];
    private static readonly Lock Gate = new();

    private static Timer? _saveTimer;
    private static Action<string>? _log;
    private static string? _path;
    private static bool _loaded;
    private static bool _dirty;
    private static int _bytes;
    private static nint _setBlobCacheFuncs;
    private static nint _createContext;

    /// <summary>
    /// Installs the cache, kept in the given file, on the ANGLE displays to come of the given graphics: before their first
    /// context is made.
    /// </summary>
    [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicFields, "Avalonia.Win32.OpenGl.Angle.D3D11AngleWin32PlatformGraphics", "Avalonia.Win32")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicFields, typeof(EglInterface))]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The fields are kept by the DynamicDependency attributes.")]
    public static void Install(string file, IPlatformGraphics graphics, Action<string>? log)
    {
        lock (Gate)
        {
            // Once: the hook stays installed (ANGLE's graphics are kept) when the renderer goes back and forth.
            if (_path != null)
            {
                return;
            }
        }

        try
        {
            // The graphics' EGL entry points and the eglCreateContext pointer Avalonia calls.
            FieldInfo? field = typeof(EglInterface).GetField("_addr_CreateContext", BindingFlags.NonPublic | BindingFlags.Instance);

            if (graphics.GetType().GetField("_egl", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(graphics) is not EglInterface egl
                || field?.GetValue(egl) is not { } current)
            {
                log?.Invoke("Shader cache: not installed (no ANGLE).");
                return;
            }

            fixed (byte* name = "eglSetBlobCacheFuncsANDROID\0"u8)
            {
                _setBlobCacheFuncs = egl.GetProcAddress((nint)name);
            }

            _createContext = current switch
            {
                nint pointer => pointer,
                Pointer boxed => (nint)Pointer.Unbox(boxed),
                _ => 0
            };

            if (_setBlobCacheFuncs == 0 || _createContext == 0)
            {
                log?.Invoke("Shader cache: not installed (no blob cache in ANGLE).");
                return;
            }

            _log = log;
            _path = file;
            delegate* unmanaged[Stdcall]<nint, nint, nint, int*, nint> hook = &CreateContext;
            field.SetValue(egl, (nint)hook);
        }
        catch (Exception ex) when (ex is MemberAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            log?.Invoke($"Shader cache: not installed ({ex.Message}).");
        }
    }

    // eglCreateContext, as Avalonia calls it (on its render thread): gives a new display the cache first.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint CreateContext(nint display, nint config, nint shareContext, int* attributes)
    {
        bool added;

        lock (Gate)
        {
            added = Displays.Add(display);
        }

        if (added)
        {
            ((delegate* unmanaged[Stdcall]<nint, delegate* unmanaged[Cdecl]<void*, nint, void*, nint, void>, delegate* unmanaged[Cdecl]<void*, nint, void*, nint, nint>, void>)_setBlobCacheFuncs)(
                display, &SetBlob, &GetBlob);
        }

        return ((delegate* unmanaged[Stdcall]<nint, nint, nint, int*, nint>)_createContext)(display, config, shareContext, attributes);
    }

    // ANGLE stores a compiled program (or shader).
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SetBlob(void* key, nint keySize, void* value, nint valueSize)
    {
        string name = Convert.ToBase64String(new ReadOnlySpan<byte>(key, (int)keySize));
        int size = (int)valueSize;

        lock (Gate)
        {
            EnsureLoaded();

            if (Entries.TryGetValue(name, out byte[]? old))
            {
                _bytes -= old.Length;
            }
            else if (_bytes + size > MaxBytes)
            {
                Entries.Clear();
                _bytes = 0;
            }

            Entries[name] = new ReadOnlySpan<byte>(value, size).ToArray();
            _bytes += size;
            _dirty = true;

            // Each new shader pushes the save back: it happens once the burst is over, on a pool thread.
            if (_saveTimer == null)
            {
                _saveTimer = new Timer(static _ => Save(), null, SaveDelayMilliseconds, Timeout.Infinite);
            }
            else
            {
                _saveTimer.Change(SaveDelayMilliseconds, Timeout.Infinite);
            }
        }
    }

    // ANGLE looks a compiled program up: returns its size, and copies it when the buffer is big enough.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint GetBlob(void* key, nint keySize, void* value, nint valueSize)
    {
        string name = Convert.ToBase64String(new ReadOnlySpan<byte>(key, (int)keySize));

        lock (Gate)
        {
            EnsureLoaded();

            if (!Entries.TryGetValue(name, out byte[]? blob))
            {
                return 0;
            }

            if (valueSize >= blob.Length)
            {
                blob.CopyTo(new Span<byte>(value, blob.Length));
            }

            return blob.Length;
        }
    }

    // Reads the file at the first lookup (on the render thread, not the UI's); a damaged file is ignored.
    private static void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;

        try
        {
            using BinaryReader reader = new(File.OpenRead(_path!));

            if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic))
            {
                return;
            }

            for (int count = reader.ReadInt32(); count > 0; count--)
            {
                string key = reader.ReadString();
                byte[] value = reader.ReadBytes(reader.ReadInt32());
                Entries[key] = value;
                _bytes += value.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A missing file is the first start's; a damaged one is replaced at the next save.
            Entries.Clear();
            _bytes = 0;
        }
    }

    /// <summary>Writes the new shaders now (at exit), if any.</summary>
    public static void Flush() => Save();

    // Writes the cache (to a temporary file, then in place), when it has new shaders.
    private static void Save()
    {
        lock (Gate)
        {
            if (!_dirty || _path == null)
            {
                return;
            }

            _dirty = false;

            try
            {
                string temporary = _path + ".tmp";

                using (BinaryWriter writer = new(File.Create(temporary)))
                {
                    writer.Write(Magic);
                    writer.Write(Entries.Count);

                    foreach ((string key, byte[] value) in Entries)
                    {
                        writer.Write(key);
                        writer.Write(value.Length);
                        writer.Write(value);
                    }
                }

                File.Move(temporary, _path, overwrite: true);
                _log?.Invoke($"Shader cache: saved {Entries.Count} programs, {_bytes / 1024} KB.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log?.Invoke($"Shader cache: not saved ({ex.Message}).");
            }
        }
    }
}
