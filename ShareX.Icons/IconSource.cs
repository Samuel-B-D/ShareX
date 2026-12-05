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

namespace ShareX.Icons;

/// <summary>The packs of compiled icon data a theme DLL can hold.</summary>
public enum IconDataPack
{
    Modern,
    Legacy,
    Flag
}

/// <summary>
/// Where the compiled icons come from. The data is not in this assembly or in ShareX.exe: it is the static data of the theme
/// DLL that is loaded (ShareX.Themes.Modern.dll, ShareX.Themes.Legacy.dll), which has ShareX.Roslyn's IconGenerator's output
/// for its packs. The loader tells this class where each pack's index and data are in the mapped DLL, and the icons are read
/// from there in place, the first time each is used. A pack the loaded DLL does not have finds nothing (Legacy icons fall back
/// to Modern ones, as for a key with no Legacy file).
/// </summary>
public static unsafe class IconSource
{
    private static readonly Pack[] Packs = new Pack[3];
    private static readonly bool[] Asked = new bool[3];

    /// <summary>
    /// Called once when a pack's icons are wanted and the loaded theme DLL has none (the Modern DLL has no Legacy icons, yet the
    /// icon pack prompt and the start screen preview the Legacy look next to the Modern one): it may set the pack from another
    /// DLL with <see cref="Set"/>. Called on the thread that asks, again only after <see cref="Reset"/>.
    /// </summary>
    public static Action<IconDataPack>? Missing { get; set; }

    /// <summary>
    /// Sets where a pack's data is (the loaded DLL's static data, which stays mapped while it is set), or clears the pack with a
    /// null <paramref name="index"/>. The cached icons are made again from the new data.
    /// </summary>
    public static void Set(IconDataPack pack, byte* index, int indexLength, byte* data, int dataLength)
    {
        Packs[(int)pack] = new Pack(index, indexLength, data, dataLength);
    }

    /// <summary>Forgets the icons read so far (the data they were read from is about to go).</summary>
    public static void Reset()
    {
        Array.Clear(Asked);
        ModernIcons.Clear();
        IconCatalog.ClearLegacy();
    }

    /// <summary>The data of the file <paramref name="name"/> of a pack, or an empty span if the pack has none.</summary>
    internal static ReadOnlySpan<byte> Find(IconDataPack pack, string name)
    {
        Pack found = Packs[(int)pack];

        if (found.Index == null && Missing != null && !Asked[(int)pack])
        {
            Asked[(int)pack] = true;
            Missing(pack);
            found = Packs[(int)pack];

            // Icons found missing before this pack came are looked up again.
            IconCatalog.ClearLegacy();
        }

        return found.Index == null
            ? default
            : IconIndex.Find(name, new ReadOnlySpan<byte>(found.Index, found.IndexLength), new ReadOnlySpan<byte>(found.Data, found.DataLength));
    }

    private readonly struct Pack(byte* index, int indexLength, byte* data, int dataLength)
    {
        public byte* Index { get; } = index;

        public int IndexLength { get; } = indexLength;

        public byte* Data { get; } = data;

        public int DataLength { get; } = dataLength;
    }
}
