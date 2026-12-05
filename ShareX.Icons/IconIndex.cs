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

/// <summary>Whatever finds the data of a file of an icon pack: <c>ModernIconData.Find</c>, <c>LegacyIconData.Find</c> or <c>FlagIconData.Find</c>.</summary>
internal delegate ReadOnlySpan<byte> IconDataFinder(string name);

/// <summary>
/// Looks up files in the index of a compiled icon pack: its names in order, each with the offset and length of its data
/// in the pack's data, all as varints (the name's length and ASCII characters first), written by the IconGenerator.
/// </summary>
internal static class IconIndex
{
    /// <summary>The data of the file <paramref name="name"/>, or an empty span if the index has none.</summary>
    public static ReadOnlySpan<byte> Find(string name, ReadOnlySpan<byte> index, ReadOnlySpan<byte> data)
    {
        int position = 0;

        while (position < index.Length)
        {
            int length = (int)ReadVarUInt(index, ref position);
            bool match = length == name.Length;

            for (int i = 0; match && i < length; i++)
            {
                match = index[position + i] == name[i];
            }

            position += length;
            int offset = (int)ReadVarUInt(index, ref position);
            int size = (int)ReadVarUInt(index, ref position);

            if (match)
            {
                return data.Slice(offset, size);
            }
        }

        return default;
    }

    private static ulong ReadVarUInt(ReadOnlySpan<byte> data, ref int position)
    {
        ulong value = 0;

        for (int shift = 0; ; shift += 7)
        {
            byte b = data[position++];
            value |= (ulong)(b & 0x7F) << shift;

            if (b < 0x80)
            {
                return value;
            }
        }
    }
}