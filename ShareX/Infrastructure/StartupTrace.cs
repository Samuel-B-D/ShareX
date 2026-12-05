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
using System.Diagnostics;
using System.Text;

namespace ShareX;

/// <summary>
/// Timestamps of the start's phases, counted from the process's creation (so the runtime's own start-up and the
/// native image's load are inside the first one), each with the process's CPU time so far. The phases are held
/// until the log exists, and written to it in one entry once the start has settled.
/// </summary>
internal static class StartupTrace
{
    private static readonly object Gate = new();
    private static readonly List<(string Phase, double Milliseconds, double CpuMilliseconds, int ThreadId)> Phases = [];
    private static long _startTimestamp;
    private static double _startOffsetMilliseconds;
    private static int _written;

    /// <summary>Sets the clock at Main's first statement: the time already spent since the process was created is the offset.</summary>
    internal static void Begin()
    {
        using Process process = Process.GetCurrentProcess();
        _startOffsetMilliseconds = Math.Max(0, (DateTime.Now - process.StartTime).TotalMilliseconds);
        _startTimestamp = Stopwatch.GetTimestamp();
        Mark("Main reached");
    }

    internal static void Mark(string phase)
    {
        double elapsed = Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds + _startOffsetMilliseconds;
        double cpu;

        using (Process process = Process.GetCurrentProcess())
        {
            cpu = process.TotalProcessorTime.TotalMilliseconds;
        }

        lock (Gate)
        {
            Phases.Add((phase, elapsed, cpu, Environment.CurrentManagedThreadId));
        }
    }

    /// <summary>Writes the phases not written yet to the debug log, the last mark being the end of the start.</summary>
    internal static void WriteSummary()
    {
        StringBuilder sb = new();

        lock (Gate)
        {
            if (_written == Phases.Count)
            {
                return;
            }

            sb.Append(_written == 0 ? "Startup phases (ms since process start, cpu ms):" : "Startup phases, continued:");

            for (; _written < Phases.Count; _written++)
            {
                (string phase, double milliseconds, double cpu, int threadId) = Phases[_written];
                sb.AppendFormat("\r\n  {0,8:F1}  cpu {1,8:F1}  [{2,2}] {3}", milliseconds, cpu, threadId, phase);
            }
        }

        DebugHelper.WriteLine(sb.ToString());
    }
}