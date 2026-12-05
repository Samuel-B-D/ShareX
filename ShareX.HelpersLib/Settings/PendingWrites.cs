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
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShareX.HelpersLib
{
    /// <summary>
    /// The files' writes still running on the thread pool (<see cref="SettingsBase{T}.SaveAsync()"/>). The pool does not keep
    /// the process alive, so the program waits for them as it ends.
    /// </summary>
    public static class PendingWrites
    {
        private static readonly HashSet<Task> writes = new HashSet<Task>();

        public static void Add(Task write)
        {
            lock (writes)
            {
                writes.Add(write);
            }

            write.ContinueWith(task =>
            {
                lock (writes)
                {
                    writes.Remove(task);
                }
            }, TaskScheduler.Default);
        }

        /// <summary>Returns once every write started has ended (a failed save is already logged by the save itself).</summary>
        public static void WaitAll()
        {
            Task[] pending;

            lock (writes)
            {
                pending = new Task[writes.Count];
                writes.CopyTo(pending);
            }

            try
            {
                Task.WaitAll(pending);
            }
            catch (AggregateException e)
            {
                DebugHelper.WriteException(e);
            }
        }
    }
}