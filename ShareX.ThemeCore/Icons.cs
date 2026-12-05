// The icons of a theme DLL: the packs ShareX.Roslyn's IconGenerator compiled into it (ShareX.ThemeCore/Theme.targets passes the
// theme's SVG files and the packs' names), exported as the two blocks of bytes each pack is, which ShareX reads in place with
// its own reader (ShareX.Icons/IconReader.cs). A pack is a number: 0 Modern, 1 Legacy, 2 Flag.
#pragma warning disable CS0169, CS0649, CA1825, IDE0051, IDE0060

namespace ShareX.Icons
{
    // The class the generator's Find calls: it is never called here (nothing exports it), the DLL only hands out the bytes.
    internal static class IconIndex
    {
        public static System.ReadOnlySpan<byte> Find(string name, System.ReadOnlySpan<byte> index, System.ReadOnlySpan<byte> data) => default;
    }
}

namespace ShareX.Themes
{
    using System;
    using System.Runtime.CompilerServices;
    using System.Runtime.InteropServices;

    public static unsafe class IconExports
    {
        [UnmanagedCallersOnly(EntryPoint = "ShareXThemeIcons", CallConvs = new[] { typeof(CallConvStdcall) })]
        public static int Icons(int pack, byte** index, int* indexLength, byte** data, int* dataLength)
        {
            switch (pack)
            {
                // (A theme with no icons, the editors', has no case but this.)
                default:
                    break;
#if ICONS_MODERN
                case 0:
                    *index = (byte*)global::ShareX.Icons.Data.ModernIconData.Index.Pointer;
                    *indexLength = global::ShareX.Icons.Data.ModernIconData.Index.Length;
                    *data = (byte*)global::ShareX.Icons.Data.ModernIconData.Data.Pointer;
                    *dataLength = global::ShareX.Icons.Data.ModernIconData.Data.Length;
                    return 1;
#endif
#if ICONS_LEGACY
                case 1:
                    *index = (byte*)global::ShareX.Icons.Data.LegacyIconData.Index.Pointer;
                    *indexLength = global::ShareX.Icons.Data.LegacyIconData.Index.Length;
                    *data = (byte*)global::ShareX.Icons.Data.LegacyIconData.Data.Pointer;
                    *dataLength = global::ShareX.Icons.Data.LegacyIconData.Data.Length;
                    return 1;
#endif
#if ICONS_FLAG
                case 2:
                    *index = (byte*)global::ShareX.Icons.Data.FlagIconData.Index.Pointer;
                    *indexLength = global::ShareX.Icons.Data.FlagIconData.Index.Length;
                    *data = (byte*)global::ShareX.Icons.Data.FlagIconData.Data.Pointer;
                    *dataLength = global::ShareX.Icons.Data.FlagIconData.Data.Length;
                    return 1;
#endif
            }

            return 0;
        }
    }
}
