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

namespace ShareX.ImageEditor.Integration;

/// <summary>
/// Lets the host ask the editor's caches (rendered emoji and similar) to let go of what only an open editor needs,
/// without touching a renderer that was never used: each one subscribes when it first runs.
/// </summary>
public static class ImageEditorCaches
{
    /// <summary>Raised on any thread; subscribers must be thread safe.</summary>
    public static event Action? ReleaseRequested;

    public static void Release() => ReleaseRequested?.Invoke();
}
