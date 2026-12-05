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
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShareX;

/// <summary>
/// When the start is over. The start has stages that end at different times (the start sequence itself, the main window's
/// first frame when it is shown, the warm-ups the window schedules); <see cref="Completed"/> completes once every stage
/// expected has reported, or after <see cref="Timeout"/> whatever is still missing. Work that can wait for the start to
/// be done (a working-set trim, the first update check, cleaning old files) awaits it, so it runs when the start no
/// longer needs the processor or the memory.
/// </summary>
internal static class StartupSettled
{
    // A stage that never reports (its window failed to open) must not hold the rest back for ever.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static readonly object Gate = new();
    private static readonly HashSet<string> Pending = [];
    private static readonly TaskCompletionSource Source = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static bool _timeoutStarted;

    /// <summary>Completes once the start is over: the start sequence, the first frame and the warm-ups all reported (or the timeout ended).</summary>
    internal static Task Completed => Source.Task;

    /// <summary>Declares a stage the start is not over without. Call it before the stage can report (and before any other stage's end can leave none expected).</summary>
    internal static void Expect(string stage)
    {
        bool startTimeout;

        lock (Gate)
        {
            Pending.Add(stage);
            startTimeout = !_timeoutStarted;
            _timeoutStarted = true;
        }

        if (startTimeout)
        {
            _ = Task.Delay(Timeout).ContinueWith(_ => Complete(), TaskScheduler.Default);
        }
    }

    /// <summary>Reports a stage as over; the last one completes <see cref="Completed"/>.</summary>
    internal static void Done(string stage)
    {
        bool completed;

        lock (Gate)
        {
            Pending.Remove(stage);
            completed = Pending.Count == 0;
        }

        StartupTrace.Mark("stage done: " + stage);

        if (completed)
        {
            Complete();
        }
    }

    private static void Complete()
    {
        if (Source.TrySetResult())
        {
            StartupTrace.Mark("start settled");
            StartupTrace.WriteSummary();
        }
    }
}