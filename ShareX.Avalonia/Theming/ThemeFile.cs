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
using Avalonia.Styling;
using ShareX.Icons;
using System.Runtime.InteropServices;

namespace ShareX.AvaloniaUI.Theming;

/// <summary>
/// The look's theme DLL: <c>ShareX.Themes.&lt;Look&gt;.dll</c> beside ShareX.exe (Modern or Legacy: the icon pack picks it), a
/// theme project's, compiled by the theme compiler into native code and static data with no runtime and no imports. ShareX.exe
/// knows no theme: it loads the one the settings name (the other when that one is missing or cannot be loaded, and a message
/// box when none can), asks it for its resources and styles, reads its icons in place, and tells it the accent.
/// Only the chosen one is ever read: how many are installed costs disk only. It is mapped with LoadLibraryExW by the config
/// thread (<see cref="Load"/>, as soon as the settings are read), while Avalonia starts on the UI thread, which joins it
/// where the theme is added (<see cref="Create"/>, before any control looks a theme up). Another look picked in the settings
/// is loaded then (<see cref="Open"/>), mounted in place of the one before (<see cref="Mount"/>), and the DLL of the look
/// before freed once nothing of its theme is left (<see cref="FreeUnused"/>).
/// </summary>
public static unsafe partial class ThemeFile
{
    private const uint LoadLibrarySearchSystem32 = 0x800;

    private const string Prefix = "ShareX.Themes.";

    /// <summary>The key of the styles in the theme's root dictionary (a <c>Styles</c> added to the application's).</summary>
    public const string StylesKey = "ShareX.Theme.Styles";

    // The DLL of the editors' styles (not a look: the same for every one), and the key of the photo editor's styles in its theme.
    private const string EditorsLook = "Editors";
    private const string PhotoEditorKey = "ShareX.PhotoEditor.Styles";

    // The look used when the settings name none, or one that is missing.
    private const string Default = "Modern";

    private static readonly TaskCompletionSource<(string Path, nint Module)> Loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static int _started;

    // The look in use: its DLL's path and module, its root, and its objects that hold the DLL's functions.
    private static string _currentPath = string.Empty;
    private static nint _currentModule;
    private static ThemeHost.Holders _currentHolders = new(0);
    private static ResourceDictionary? _root;
    private static IStyle? _styles;

    // The DLLs of the looks used before, still mapped (FreeUnused).
    private static readonly List<(nint Module, ThemeHost.Holders Holders)> Retired = [];

    /// <summary>Called with the phases of the load (the start's trace), from the thread that does them.</summary>
    public static Action<string>? Trace { get; set; }

    /// <summary>Called with what the loader did that matters in a log (a theme missing, a DLL kept or freed).</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>The look in use: the name of the theme DLL loaded (Modern or Legacy).</summary>
    public static string Current => Look(_currentPath);

    /// <summary>The look in use's root dictionary (its resources), or null before the theme is made.</summary>
    public static ResourceDictionary? Root => _root;

    /// <summary>The looks beside ShareX.exe, in name order: each theme DLL's name.</summary>
    public static string[] Installed()
    {
        List<string> looks = [];

        foreach (string file in Directory.GetFiles(AppContext.BaseDirectory, $"{Prefix}*.dll"))
        {
            if (!IsEditors(file))
            {
                looks.Add(Look(file));
            }
        }

        looks.Sort(StringComparer.Ordinal);
        return [.. looks];
    }

    /// <summary>
    /// Maps the look's DLL (the config thread, once the settings name it). Its dependencies: none (the system folder only, to be
    /// sure). An empty or missing look is the other one (Modern first), else the first theme beside ShareX.exe.
    /// </summary>
    public static void Load(string look)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        Trace?.Invoke("theme DLL mapping");
        string path = Named(look.Length == 0 ? Default : look);
        nint module = Map(path);

        if (module == 0)
        {
            Log?.Invoke($"The theme {path} is missing or cannot be loaded: another one instead.");
            path = First(path);
            module = Map(path);
        }

        Trace?.Invoke("theme DLL mapped");
        Loaded.TrySetResult((path, module));
    }

    /// <summary>
    /// The look's root dictionary (the UI thread): waits for the DLL to be mapped (and loads the default one itself when nothing
    /// started the load, for a window shown before the settings are known), then builds its theme. Ends the process with a
    /// message when no theme can be used.
    /// </summary>
    public static ResourceDictionary Create()
    {
        Load(string.Empty);
        (string path, nint module) = Loaded.Task.GetAwaiter().GetResult();

        if (Made(path, module) is { } made)
        {
            return made;
        }

        // The mapped DLL is unusable (not a theme, or built for another ShareX): the others beside it are tried.
        foreach (string other in Installed())
        {
            string otherPath = Named(other);

            if (!string.Equals(otherPath, path, StringComparison.OrdinalIgnoreCase) && Made(otherPath, Map(otherPath)) is { } fallback)
            {
                return fallback;
            }
        }

        MessageBoxW(0, $"The theme {path} {Problem(module)}, and there is no other one beside ShareX.exe. Reinstall ShareX.", "ShareX", 0x10);
        Environment.Exit(1);
        return null!;
    }

    /// <summary>
    /// Another look's root dictionary, its DLL loaded now (the icon pack changed in the settings: the caller mounts it); null when
    /// that look is the one in use, or cannot be used (logged; the look in use stays). The DLL of the look in use until now stays
    /// mapped until nothing of its theme is left (<see cref="FreeUnused"/>).
    /// </summary>
    public static ResourceDictionary? Open(string look)
    {
        string path = Named(look);

        if (string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        (nint Module, ThemeHost.Holders Holders) before = (_currentModule, _currentHolders);
        nint module = Map(path);

        if (Made(path, module) is not { } made)
        {
            if (module != 0)
            {
                FreeLibrary(module);
            }

            return null;
        }

        Retired.Add(before);
        return made;
    }

    /// <summary>
    /// Puts the theme made last in the application: its root dictionary among the application's resources, its styles among its
    /// styles, in place of those of the look before. Resources are looked up from the last merged dictionary: the theme's goes
    /// first, so what the application and <see cref="ThemeManager"/> add after it (the spacing) overrides its defaults.
    /// </summary>
    public static void Mount(Application application, ResourceDictionary? replacing = null, IStyle? replacingStyles = null)
    {
        if (replacing != null)
        {
            application.Resources.MergedDictionaries.Remove(replacing);
        }

        if (replacingStyles != null)
        {
            application.Styles.Remove(replacingStyles);
        }

        application.Resources.MergedDictionaries.Insert(0, _root!);

        if (_styles != null)
        {
            application.Styles.Insert(0, _styles);
        }
    }

    /// <summary>The styles of the look in use (null before it is made), for the one after it to replace.</summary>
    public static IStyle? Styles => _styles;

    /// <summary>
    /// Frees the DLLs of the looks no longer in use whose theme is gone: none of its objects that hold the DLL's functions
    /// (its dictionary, templates, deferred entries) is left after a full collection, so nothing can call into it again. One
    /// still in use (a control of the old look not collected yet: a window opened before the switch) stays mapped, and is
    /// tried again at the next call.
    /// </summary>
    public static void FreeUnused()
    {
        if (Retired.Count == 0)
        {
            return;
        }

        GC.Collect();

        for (int i = Retired.Count - 1; i >= 0; i--)
        {
            (nint module, ThemeHost.Holders holders) = Retired[i];
            int alive = 0;

            foreach (WeakReference holder in holders)
            {
                if (holder.IsAlive)
                {
                    alive++;
                }
            }

            if (alive > 0)
            {
                Log?.Invoke($"Theme DLL kept: {alive} of its objects are still in use.");
                continue;
            }

            ThemeHost.ForgetStrings();
            FreeLibrary(module);
            Retired.RemoveAt(i);
            Log?.Invoke("Theme DLL of the look before freed.");
        }
    }

    // The DLL's theme built, the look in use from then on; null (logged) when it cannot be used.
    private static ResourceDictionary? Made(string path, nint module)
    {
        if (Problem(module) is { } problem)
        {
            Log?.Invoke($"The theme {path} {problem}.");
            return null;
        }

        ThemeHost.Holders holders = new(256);
        ResourceDictionary made = ThemeHost.Create(GetProcAddress(module, "ShareXCreateTheme"), GetProcAddress(module, "ShareXThemeAccent"), holders);

        _currentPath = path;
        _currentModule = module;
        _currentHolders = holders;
        _root = made;
        _styles = made.TryGetResource(StylesKey, null, out object? styles) ? styles as IStyle : null;
        SetIcons(module);
        return made;
    }

    // Where the DLL's icon packs are, for the icons to be read in place: the packs it has, and none of those it has not. The
    // icons read before (from the DLL of the look before) are forgotten.
    // The editors' DLL, mapped when the first editor window needs it (never freed: its styles are needed again by every window).
    private static nint _editorsModule;
    private static bool _editorsTried;

    /// <summary>
    /// A new styles object of the photo editor's theme for a window (a Styles has one owner), from the editors' DLL, which is mapped
    /// the first time: null (logged once) when it is missing or cannot be used, and the window shows without the editor's styles.
    /// </summary>
    public static Styles? CreatePhotoEditorStyles()
    {
        if (!_editorsTried)
        {
            _editorsTried = true;
            string path = Named(EditorsLook);
            nint module = Map(path);

            if (Problem(module) is { } problem)
            {
                Log?.Invoke($"The editors' theme {path} {problem}.");
                if (module != 0)
                {
                    FreeLibrary(module);
                }
            }
            else
            {
                _editorsModule = module;
            }
        }

        if (_editorsModule == 0)
        {
            return null;
        }

        ResourceDictionary made = ThemeHost.CreateAdditional(GetProcAddress(_editorsModule, "ShareXCreateTheme"), new ThemeHost.Holders(64));
        return made.TryGetResource(PhotoEditorKey, null, out object? styles) ? styles as Styles : null;
    }

    // The DLL of another look mapped only for the icons of a pack the look in use has none of (a preview of the other icon pack).
    private static nint _previewModule;

    private static void SetPreviewIcons(IconDataPack pack)
    {
        // Only a look's own pack is looked for in its DLL (the flags are in both).
        if (pack == IconDataPack.Flag || _previewModule != 0)
        {
            return;
        }

        nint module = Map(Named(pack.ToString()));

        if (module == 0)
        {
            return;
        }

        nint export = GetProcAddress(module, "ShareXThemeIcons");
        byte* index = null;
        byte* data = null;
        int indexLength = 0;
        int dataLength = 0;

        if (export != 0 && Problem(module) == null
            && ((delegate* unmanaged[Stdcall]<int, byte**, int*, byte**, int*, int>)export)((int)pack, &index, &indexLength, &data, &dataLength) != 0)
        {
            _previewModule = module;
            IconSource.Set(pack, index, indexLength, data, dataLength);
        }
        else
        {
            FreeLibrary(module);
        }
    }

    private static void SetIcons(nint module)
    {
        nint export = GetProcAddress(module, "ShareXThemeIcons");
        IconSource.Missing = SetPreviewIcons;

        for (int pack = 0; pack < 3; pack++)
        {
            byte* index = null;
            byte* data = null;
            int indexLength = 0;
            int dataLength = 0;
            bool has = export != 0 && ((delegate* unmanaged[Stdcall]<int, byte**, int*, byte**, int*, int>)export)(pack, &index, &indexLength, &data, &dataLength) != 0;
            IconSource.Set((IconDataPack)pack, has ? index : null, indexLength, has ? data : null, dataLength);
        }

        IconSource.Reset();

        // The preview of the look before is no longer pointed to by any pack.
        if (_previewModule != 0)
        {
            FreeLibrary(_previewModule);
            _previewModule = 0;
        }
    }

    // Why the mapped DLL is not a theme ShareX can use; null when it is.
    private static string? Problem(nint module)
    {
        nint create = module == 0 ? 0 : GetProcAddress(module, "ShareXCreateTheme");
        nint surface = module == 0 ? 0 : GetProcAddress(module, "ShareXThemeSurface");

        return module == 0 ? "is missing or cannot be loaded"
            : create == 0 || surface == 0 ? "is not a ShareX theme"
            : ((delegate* unmanaged[Stdcall]<uint>)surface)() != ThemeSurface.Hash ? "was built for another version of ShareX"
            : null;
    }

    // The editors' DLL is a theme DLL beside the looks, but not a look.
    private static bool IsEditors(string path) => string.Equals(Look(path), EditorsLook, StringComparison.OrdinalIgnoreCase);

    // A theme DLL's look: its file name between the prefix and ".dll".
    private static string Look(string path)
    {
        ReadOnlySpan<char> name = Path.GetFileName(path.AsSpan());
        return name.Length > Prefix.Length + 4 ? name[Prefix.Length..^4].ToString() : string.Empty;
    }

    private static string Named(string look) => string.Concat(AppContext.BaseDirectory, Prefix, look, ".dll");

    // The DLL mapped, or 0: none for an empty path or a look naming no file of the folder.
    private static nint Map(string path) =>
        path.Length == 0 || path.AsSpan(AppContext.BaseDirectory.Length).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            ? 0
            : LoadLibraryExW(path, 0, LoadLibrarySearchSystem32);

    // The other theme beside ShareX.exe than the one that is missing, in name order: Modern before Legacy; none (an empty path)
    // when there is none.
    private static string First(string except)
    {
        string first = string.Empty;

        foreach (string file in Directory.EnumerateFiles(AppContext.BaseDirectory, $"{Prefix}*.dll"))
        {
            if (!IsEditors(file) && !string.Equals(file, except, StringComparison.OrdinalIgnoreCase) && (first.Length == 0 || string.CompareOrdinal(file, first) < 0))
            {
                first = file;
            }
        }

        return first;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadLibraryExW(string path, nint file, uint flags);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetProcAddress(nint module, string name);

    [LibraryImport("kernel32.dll")]
    private static partial int FreeLibrary(nint module);

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint owner, string text, string caption, uint type);
}
