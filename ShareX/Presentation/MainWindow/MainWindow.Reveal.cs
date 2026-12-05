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

using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using ShareX.HelpersLib;
using System;
using System.Threading.Tasks;

namespace ShareX;

/// <summary>
/// The window shown only once it has drawn: cloaked (DWMWA_CLOAK) before its first show, so Windows composes nothing of
/// it while it opens (no empty window, painted in the system's default color, before Avalonia's first frame), and
/// uncloaked the moment Avalonia's compositor has rendered that first frame. Later shows of the hidden window already
/// have their content, so they are not cloaked.
/// </summary>
public partial class MainWindow
{
    // A frame that never comes (no compositor, an exception while drawing) must not leave the window invisible.
    private static readonly TimeSpan RevealTimeout = TimeSpan.FromSeconds(2);

    private bool _firstShown;
    private bool _revealPending;
    private bool _cloaked;

    // Before the window's first Show: its handle exists once it is constructed.
    private void CloakBeforeFirstShow()
    {
        if (_firstShown)
        {
            return;
        }

        _firstShown = true;
        _revealPending = true;

        if (OperatingSystem.IsWindows() && TryGetPlatformHandle() is { } handle)
        {
            _cloaked = SetCloaked(handle.Handle, true);
        }

        StartupTrace.Mark("main window cloaked and shown");
    }

    // After the first Show, its first layout done: uncloaked once the compositor has rendered what was committed so far.
    private async void RevealAfterFirstFrame()
    {
        if (!_revealPending)
        {
            return;
        }

        _revealPending = false;

        try
        {
            if (Compositor.TryGetDefaultCompositor() is { } compositor)
            {
                Task rendered = compositor.RequestCompositionBatchCommitAsync().Rendered;
                await Task.WhenAny(rendered, Task.Delay(RevealTimeout));
            }
        }
        catch (Exception e)
        {
            DebugHelper.WriteException(e, "Waiting for the main window's first frame failed.");
        }
        finally
        {
            if (_cloaked && TryGetPlatformHandle() is { } handle)
            {
                SetCloaked(handle.Handle, false);
            }

            _cloaked = false;
            StartupTrace.Mark("main window first frame rendered");
            StartupSettled.Done("main window first frame");
        }
    }

    private static bool SetCloaked(IntPtr window, bool cloaked)
    {
        int value = cloaked ? 1 : 0;
        return NativeMethods.DwmSetWindowAttribute(window, (int)DWMWINDOWATTRIBUTE.DWMWA_CLOAK, ref value, sizeof(int)) == 0;
    }
}