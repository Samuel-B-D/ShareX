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
using Avalonia.Media;
using Avalonia.Styling;
using ShareX.AvaloniaUI.Theming;

namespace ShareX.PhotoEditor.UI.Theme;

/// <summary>Applies the Photo editor's dark, compact theme to its windows.</summary>
public static class PhotoEditorTheme
{
    /// <summary>The configured ShareX accent color for code that draws without resources; follows accent changes.</summary>
    public static SolidColorBrush AccentBrush { get; } = CreateAccentBrush();

    private static SolidColorBrush CreateAccentBrush()
    {
        object? resource = null;
        Application.Current?.TryFindResource("ShareX.Color.Accent.Start", ThemeManager.GetCurrentTheme(), out resource);
        SolidColorBrush brush = new(resource is Color color ? color : Colors.White);
        ThemeManager.AccentColorChanged += (_, accent) => brush.Color = accent;
        return brush;
    }

    /// <summary>Accent colored text on the editor's dark chrome, readable at 4.5:1; follows accent changes.</summary>
    public static SolidColorBrush AccentTextBrush { get; } = CreatePaletteBrush(palette => palette.Text);

    /// <summary>Accent colored indicators (tab bars, markers, borders) on the editor's dark chrome, visible at 3:1; follows accent changes.</summary>
    public static SolidColorBrush AccentBorderBrush { get; } = CreatePaletteBrush(palette => palette.Border);

    // The editor is always dark, so its accent text and indicators come from the dark palette whatever the app theme is.
    private static SolidColorBrush CreatePaletteBrush(Func<AccentPalette, Color> select)
    {
        SolidColorBrush brush = new(GetDarkPaletteColor(select));
        ThemeManager.AccentColorChanged += (_, _) => brush.Color = GetDarkPaletteColor(select);
        return brush;
    }

    private static Color GetDarkPaletteColor(Func<AccentPalette, Color> select)
    {
        AccentPalette? palette = ThemeManager.GetAccentPalette(ThemeManager.ShareXDark);
        return palette != null ? select(palette) : AccentBrush.Color;
    }

    public static void Apply(Window window)
    {
        window.RequestedThemeVariant = ThemeVariant.Dark;
        // The styles are in the editors' theme DLL (one object for each window); a missing DLL leaves the window unstyled, logged.
        if (ThemeFile.CreatePhotoEditorStyles() is { } styles)
        {
            window.Styles.Add(styles);
        }

        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("PE.Brush.Chrome"));
        window.FontFamily = new FontFamily("Segoe UI");
        window.FontSize = 12;

        // The photo editor keeps its own icons whatever icon pack the app uses.
        IconPackScope.SetPack(window, IconPack.Modern);
    }
}
