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
    /// <summary>
    /// Minimal COM support through raw vtables, so no built-in COM interop (ComImport, RCW, marshalling stubs) is needed.
    /// Interface pointers are plain void*: slots 0 to 2 are IUnknown, interface methods follow in declaration order.
    /// </summary>
    internal static unsafe partial class RawCom
    {
        public const int CLSCTX_INPROC_SERVER = 1;
        public const uint COINIT_MULTITHREADED = 0;
        public const uint COINIT_APARTMENTTHREADED = 2;
        public const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);
        public const int REGDB_E_CLASSNOTREG = unchecked((int)0x80040154);

        [LibraryImport("ole32.dll")]
        public static partial int CoInitializeEx(void* reserved, uint flags);

        [LibraryImport("ole32.dll")]
        public static partial void CoUninitialize();

        [LibraryImport("ole32.dll")]
        public static partial int CoCreateInstance(Guid* clsid, void* outer, int context, Guid* iid, void** result);

        public static void** VTable(void* instance)
        {
            return *(void***)instance;
        }

        public static int QueryInterface(void* instance, Guid* iid, void** result)
        {
            return ((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)VTable(instance)[0])(instance, iid, result);
        }

        public static void Release(void* instance)
        {
            if (instance != null)
            {
                ((delegate* unmanaged[Stdcall]<void*, uint>)VTable(instance)[2])(instance);
            }
        }

        /// <summary>
        /// Makes COM usable on the calling thread. Returns true when a matching <see cref="CoUninitialize"/> is required.
        /// Threads that already joined another apartment model are fine to use as they are.
        /// </summary>
        public static bool TryInitialize(uint model, out bool usable)
        {
            int hr = CoInitializeEx(null, model);
            usable = hr >= 0 || hr == RPC_E_CHANGED_MODE;
            return hr >= 0;
        }
    }
}
