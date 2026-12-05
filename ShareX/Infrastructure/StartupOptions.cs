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

using ShareX.HelpersLib;
using System.Threading.Tasks;

namespace ShareX;

internal static class StartupOptions
{
    internal static bool MultiInstance { get; set; }
    internal static bool Portable { get; set; }
    internal static bool SilentRun { get; set; }
    internal static bool Sandbox { get; set; }

    private static Task<bool>? _isAdmin;

    /// <summary>
    /// Whether the process is elevated. Asking Windows for the identity is slow enough to start in the background (<see cref="BeginDetectAdmin"/>,
    /// the first statements of Main) and wait for here, where the answer is first needed.
    /// </summary>
    internal static bool IsAdmin => (_isAdmin ??= Task.FromResult(Helpers.IsAdministrator())).GetAwaiter().GetResult();

    internal static void BeginDetectAdmin() => _isAdmin = Task.Run(Helpers.IsAdministrator);

    internal static bool IgnoreHotkeyWarning { get; set; }
    internal static bool AutoClose { get; set; }
}
