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

using System;
using System.Runtime.InteropServices;

namespace ShareX.HelpersLib
{
    /// <summary>The memory of this process: what it uses, and giving its pages back to Windows.</summary>
    public static partial class ProcessMemory
    {
        // GetCurrentProcess(): a pseudo handle for this process, never to be closed.
        private static readonly IntPtr CurrentProcess = new IntPtr(-1);

        /// <summary>This process's working set and private bytes (the commit charge), in bytes; 0 if unreadable.</summary>
        public static void Read(out long workingSet, out long privateBytes)
        {
            ProcessMemoryCounters counters = new ProcessMemoryCounters { Size = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };

            if (K32GetProcessMemoryInfo(CurrentProcess, ref counters, counters.Size))
            {
                workingSet = (long)counters.WorkingSetSize;
                privateBytes = (long)counters.PrivateUsage;
            }
            else
            {
                workingSet = 0;
                privateBytes = 0;
            }
        }

        /// <summary>
        /// Empties this process's working set: Windows takes its pages out of physical memory, keeping the private ones
        /// that were written in its compressed store and dropping the others (code, mapped files, read again from disk if
        /// needed). The process faults back in the pages it uses again, the others stay out.
        /// </summary>
        public static bool EmptyWorkingSet() => K32EmptyWorkingSet(CurrentProcess);

        // PROCESS_MEMORY_COUNTERS_EX
        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessMemoryCounters
        {
            public uint Size;
            public uint PageFaultCount;
            public nuint PeakWorkingSetSize;
            public nuint WorkingSetSize;
            public nuint QuotaPeakPagedPoolUsage;
            public nuint QuotaPagedPoolUsage;
            public nuint QuotaPeakNonPagedPoolUsage;
            public nuint QuotaNonPagedPoolUsage;
            public nuint PagefileUsage;
            public nuint PeakPagefileUsage;
            public nuint PrivateUsage;
        }

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool K32GetProcessMemoryInfo(IntPtr process, ref ProcessMemoryCounters counters, uint size);

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool K32EmptyWorkingSet(IntPtr process);
    }
}
