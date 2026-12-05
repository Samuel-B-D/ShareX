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

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ShareX.Roslyn.Icons
{
    /// <summary>
    /// Compiles the SVG files an assembly passes as AdditionalFiles with an <c>IconPack</c> metadata value (ShareX.Icons: the
    /// Modern and Legacy icons and the language flags) into drawing data, so no SVG is parsed at run time. Generates one
    /// class per pack, ShareX.Icons.Data.{Pack}IconData, with <c>Find(name)</c>: the data of the file <c>name</c>.svg, as a
    /// ReadOnlySpan over the assembly's read-only data, or an empty span. Everything a pack needs is in its class, so a pack
    /// can live in an assembly of its own. The format is written by <see cref="IconData"/> and read by
    /// ShareX.Icons/IconReader.cs; keep them together.
    /// <para>
    /// Supported: path (every command, stored as absolute M L C Q A Z), rect, circle, ellipse, polygon, polyline, line, g,
    /// transforms, opacity, fill and stroke (solid, currentColor, linear and radial gradients), dashes, fill rules and
    /// masks (compiled as the clip they show). Anything else is a warning (SXI001) and is left out; a malformed file is an
    /// error (SXI002).
    /// </para>
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed partial class IconGenerator : IIncrementalGenerator
    {
        private const string PackMetadata = "build_metadata.AdditionalFiles.IconPack";

        private static readonly DiagnosticDescriptor Unsupported = new DiagnosticDescriptor("SXI001",
            "Unsupported SVG feature",
            "{0}",
            "ShareX.Icons", DiagnosticSeverity.Warning, true);

        private static readonly DiagnosticDescriptor Malformed = new DiagnosticDescriptor("SXI002",
            "Malformed SVG file",
            "{0}",
            "ShareX.Icons", DiagnosticSeverity.Error, true);

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            IncrementalValuesProvider<IconModel> icons = context.AdditionalTextsProvider
                .Combine(context.AnalyzerConfigOptionsProvider)
                .Select(static (pair, cancellationToken) =>
                {
                    AnalyzerConfigOptions options = pair.Right.GetOptions(pair.Left);

                    if (!options.TryGetValue(PackMetadata, out string? pack) || string.IsNullOrWhiteSpace(pack))
                    {
                        return null;
                    }

                    return Compile(pair.Left, pack.Trim(), cancellationToken);
                })
                .Where(static icon => icon != null)
                .Select(static (icon, _) => icon!);

            context.RegisterSourceOutput(icons.Collect(), static (spc, all) =>
            {
                foreach (IconModel icon in all)
                {
                    foreach (IconDiagnostic diagnostic in icon.Diagnostics)
                    {
                        Location location = Location.Create(icon.FilePath, default, default);
                        spc.ReportDiagnostic(Diagnostic.Create(diagnostic.IsError ? Malformed : Unsupported, location, diagnostic.Message));
                    }
                }

                foreach (IGrouping<string, IconModel> pack in all.Where(icon => icon.Data != null).GroupBy(icon => icon.Pack, StringComparer.Ordinal))
                {
                    spc.AddSource(pack.Key + "IconData.g.cs", Emit(pack.Key, pack.OrderBy(icon => icon.Name, StringComparer.Ordinal).ToList()));
                }
            });
        }

        private static IconModel Compile(AdditionalText text, string pack, System.Threading.CancellationToken cancellationToken)
        {
            string name = Path.GetFileNameWithoutExtension(text.Path);
            List<IconDiagnostic> diagnostics = new List<IconDiagnostic>();
            byte[]? data = null;

            try
            {
                string content = text.GetText(cancellationToken)?.ToString() ?? "";

                if (name.Any(c => c > 127))
                {
                    throw new SvgException("The file name must be ASCII.");
                }

                data = new SvgCompiler(diagnostics).Compile(XDocument.Parse(content));
            }
            catch (Exception e) when (e is SvgException || e is XmlException || e is FormatException || e is IndexOutOfRangeException || e is ArgumentException)
            {
                diagnostics.Add(new IconDiagnostic(true, name + ".svg: " + e.Message));
            }

            return new IconModel(pack, name, text.Path, data, diagnostics.ToImmutableArray());
        }

        private static string Emit(string pack, List<IconModel> icons)
        {
            IconData index = new IconData();
            IconData data = new IconData();

            foreach (IconModel icon in icons)
            {
                index.Text(icon.Name);
                index.UInt(data.Length);
                index.UInt(icon.Data!.Length);
                data.Raw(icon.Data);
            }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("// <auto-generated/>");
            sb.AppendLine("// The SVG files of the " + pack + " icons, compiled by ShareX.Roslyn's IconGenerator (" + icons.Count + " files).");
            sb.AppendLine("#nullable enable");
            sb.AppendLine();
            sb.AppendLine("namespace ShareX.Icons.Data;");
            sb.AppendLine();
            sb.AppendLine("/// <summary>The compiled " + pack + " icons: <see cref=\"Find\"/> returns the data of a file, read by IconReader.</summary>");
            sb.AppendLine("internal static class " + pack + "IconData");
            sb.AppendLine("{");
            sb.AppendLine("    /// <summary>The data of the file <paramref name=\"name\"/>.svg, or an empty span if the pack has no such file.</summary>");
            sb.AppendLine("    public static global::System.ReadOnlySpan<byte> Find(string name) => global::ShareX.Icons.IconIndex.Find(name, Index, Data);");
            sb.AppendLine();
            AppendBytes(sb, "Index", index.ToArray());
            sb.AppendLine();
            AppendBytes(sb, "Data", data.ToArray());
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static void AppendBytes(StringBuilder sb, string property, byte[] bytes)
        {
            sb.Append("    internal static global::System.ReadOnlySpan<byte> ").Append(property).AppendLine(" => new byte[]");
            sb.AppendLine("    {");

            for (int i = 0; i < bytes.Length; i += 32)
            {
                sb.Append("        ");

                for (int j = i; j < Math.Min(i + 32, bytes.Length); j++)
                {
                    sb.Append(bytes[j]).Append(',');
                }

                sb.AppendLine();
            }

            sb.AppendLine("    };");
        }

        private sealed class SvgException : Exception
        {
            public SvgException(string message) : base(message)
            {
            }
        }

        private sealed class IconDiagnostic : IEquatable<IconDiagnostic>
        {
            public bool IsError { get; }
            public string Message { get; }

            public IconDiagnostic(bool isError, string message)
            {
                IsError = isError;
                Message = message;
            }

            public bool Equals(IconDiagnostic? other) => other != null && IsError == other.IsError && Message == other.Message;
            public override bool Equals(object? obj) => Equals(obj as IconDiagnostic);
            public override int GetHashCode() => Message.GetHashCode();
        }

        /// <summary>One compiled file, with the equality that lets the incremental pipeline skip files that did not change.</summary>
        private sealed class IconModel : IEquatable<IconModel>
        {
            public string Pack { get; }
            public string Name { get; }
            public string FilePath { get; }
            public byte[]? Data { get; }
            public ImmutableArray<IconDiagnostic> Diagnostics { get; }

            public IconModel(string pack, string name, string filePath, byte[]? data, ImmutableArray<IconDiagnostic> diagnostics)
            {
                Pack = pack;
                Name = name;
                FilePath = filePath;
                Data = data;
                Diagnostics = diagnostics;
            }

            public bool Equals(IconModel? other)
            {
                return other != null && Pack == other.Pack && Name == other.Name && FilePath == other.FilePath &&
                    (Data == null ? other.Data == null : other.Data != null && Enumerable.SequenceEqual(Data, other.Data)) &&
                    Enumerable.SequenceEqual(Diagnostics, other.Diagnostics);
            }

            public override bool Equals(object? obj) => Equals(obj as IconModel);
            public override int GetHashCode() => Name.GetHashCode() ^ (Data?.Length ?? 0);
        }

        /// <summary>
        /// The icon data format (little-endian, ShareX.Icons/IconReader.cs reads it). A number is a varint
        /// <c>zigzag(scaled) &lt;&lt; 3 | d</c>: the value is <c>scaled / 10^d</c>, which is exactly the double the decimal text
        /// parses to; d = 7 means the 8 bytes of the double follow. Path coordinates are written with the fewest
        /// decimals that give the same float, which is all a renderer keeps.
        /// <code>
        /// file     = viewBox(x y w h numbers) gradientCount gradient* maskCount mask* nodeCount node*
        /// gradient = kind(0 linear: x1 y1 x2 y2, 1 radial: cx cy fx fy r, numbers) stopCount (offset number, argb uint32)*
        /// mask     = opCount (flags(1 show, 2 stroke) geometry transform [pen if stroke])*
        /// node     = 'G' flags(1 transform, 2 opacity, 4 mask) [transform] [opacity number] [mask index] nodeCount node*
        ///          | 'S' flags [transform] [opacity] [mask] geometry fill stroke [pen if stroke is not none]
        /// geometry = 'P' fillRule(0 nonzero, 1 evenodd) (M x y | L x y | C x1 y1 x2 y2 x y | Q x1 y1 x y | A x y rx ry angle flags(1 large, 2 clockwise) | Z | O)* '.'
        ///          | 'R' x y width height rx ry | 'E' x y width height (the ellipse's bounds)
        /// transform= count (t dx dy | s sx sy | r angle | R angle cx cy | m a b c d e f)*   (in the order written in the SVG)
        /// paint    = 0 none | 1 currentColor opacity | 2 argb uint32 | 3 gradient index, opacity
        /// pen      = width flags(1-2 cap, 4-8 join (shifted by 2), 16 miter limit follows, 32 dashes follow) [miter] [dashCount dash*]
        /// </code>
        /// </summary>
        private sealed class IconData
        {
            private static readonly double[] Pow10 = { 1, 10, 100, 1000, 10000, 100000, 1000000 };

            private readonly List<byte> _bytes = new List<byte>();

            public int Length => _bytes.Count;

            public byte[] ToArray() => _bytes.ToArray();

            public void Byte(int value) => _bytes.Add((byte)value);

            public void Raw(byte[] bytes) => _bytes.AddRange(bytes);

            public void UInt(int value) => VarUInt((ulong)value);

            public void Text(string text)
            {
                UInt(text.Length);

                foreach (char c in text)
                {
                    Byte(c);
                }
            }

            public void Argb(uint value)
            {
                for (int i = 0; i < 4; i++)
                {
                    Byte((int)(value >> (8 * i)) & 0xFF);
                }
            }

            private void VarUInt(ulong value)
            {
                while (value >= 0x80)
                {
                    _bytes.Add((byte)(value | 0x80));
                    value >>= 7;
                }

                _bytes.Add((byte)value);
            }

            /// <summary>The exact double.</summary>
            public void Number(double value) => Number(value, false);

            /// <summary>The double, rounded as far as the float it makes stays the same.</summary>
            public void Coordinate(double value) => Number(value, true);

            private void Number(double value, bool floatPrecision)
            {
                if (!double.IsNaN(value) && !double.IsInfinity(value) && !(value == 0 && 1 / value < 0))
                {
                    for (int d = 0; d < Pow10.Length; d++)
                    {
                        double scaled = Math.Round(value * Pow10[d]);

                        if (Math.Abs(scaled) >= 1L << 50)
                        {
                            break;
                        }

                        double candidate = scaled / Pow10[d];

                        if (floatPrecision ? (float)candidate == (float)value : candidate == value)
                        {
                            long integer = (long)scaled;
                            VarUInt((((ulong)((integer << 1) ^ (integer >> 63))) << 3) | (uint)d);
                            return;
                        }
                    }
                }

                VarUInt(7);
                long bits = BitConverter.DoubleToInt64Bits(value);

                for (int i = 0; i < 8; i++)
                {
                    _bytes.Add((byte)(bits >> (8 * i)));
                }
            }
        }

        private enum PaintKind { None, CurrentColor, Solid, Gradient }

        private struct Paint
        {
            public PaintKind Kind;
            public double Opacity;
            public uint Argb;
            public int Gradient;

            public bool IsNone => Kind == PaintKind.None;
        }

        /// <summary>The painting properties that SVG passes from a group to its children.</summary>
        private sealed class Style
        {
            public static readonly Style Default = new Style
            {
                Fill = "#000",
                Stroke = "none",
                StrokeWidth = 1,
                LineCap = 0,
                LineJoin = 0,
                MiterLimit = 4,
                Dashes = null,
                FillOpacity = 1,
                StrokeOpacity = 1,
                EvenOdd = false
            };

            public string Fill = "";
            public string Stroke = "";
            public double StrokeWidth;
            public int LineCap; // PenLineCap: 0 flat, 1 round, 2 square
            public int LineJoin; // PenLineJoin: 0 miter, 1 round, 2 bevel
            public double MiterLimit;
            public double[]? Dashes;
            public double FillOpacity;
            public double StrokeOpacity;
            public bool EvenOdd;
        }

        private sealed class SvgCompiler
        {
            private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

            // Presentation attributes and elements that ShareX's icons do not use and that would be drawn wrongly if they were ignored silently.
            private static readonly HashSet<string> UnsupportedAttributes = new HashSet<string>
            {
                "style", "class", "clip-path", "filter", "stroke-dashoffset", "display", "visibility", "gradientTransform",
                "gradientUnits", "spreadMethod", "href", "marker-start", "marker-mid", "marker-end", "paint-order",
                "vector-effect", "mix-blend-mode", "color", "mask-type", "maskContentUnits", "patternUnits"
            };

            private static readonly HashSet<string> Ignored = new HashSet<string>
            {
                "title", "desc", "metadata"
            };

            private readonly List<IconDiagnostic> _diagnostics;
            private readonly Dictionary<string, XElement> _gradientElements = new Dictionary<string, XElement>(StringComparer.Ordinal);
            private readonly Dictionary<string, XElement> _maskElements = new Dictionary<string, XElement>(StringComparer.Ordinal);
            private readonly List<string> _gradients = new List<string>();
            private readonly List<string> _masks = new List<string>();
            private readonly Dictionary<string, int> _gradientIndexes = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly Dictionary<string, int> _maskIndexes = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly List<byte[]> _gradientData = new List<byte[]>();
            private readonly List<byte[]> _maskData = new List<byte[]>();

            public SvgCompiler(List<IconDiagnostic> diagnostics)
            {
                _diagnostics = diagnostics;
            }

            private void Warn(string message) => _diagnostics.Add(new IconDiagnostic(false, message));

            public byte[] Compile(XDocument document)
            {
                XElement root = document.Root ?? throw new SvgException("The SVG file is empty.");

                if (root.Name != Svg + "svg")
                {
                    throw new SvgException("The root element is not an SVG <svg>.");
                }

                double[] viewBox = ParseNumbers(root.Attribute("viewBox")?.Value ?? throw new SvgException("The SVG file has no viewBox."));

                if (viewBox.Length != 4 || viewBox[2] <= 0 || viewBox[3] <= 0)
                {
                    throw new SvgException("The SVG viewBox is not valid.");
                }

                foreach (XElement element in root.Descendants())
                {
                    string? id = element.Attribute("id")?.Value;

                    if (id == null)
                    {
                        continue;
                    }

                    Dictionary<string, XElement>? table = element.Name == Svg + "linearGradient" || element.Name == Svg + "radialGradient" ? _gradientElements :
                        element.Name == Svg + "mask" ? _maskElements : null;

                    if (table != null)
                    {
                        if (table.ContainsKey(id))
                        {
                            throw new SvgException("The id \"" + id + "\" is used twice.");
                        }

                        table[id] = element;
                    }
                }

                IconData body = new IconData();
                List<byte[]> nodes = ReadChildren(root, Derive(Style.Default, root));
                body.UInt(nodes.Count);

                foreach (byte[] node in nodes)
                {
                    body.Raw(node);
                }

                IconData file = new IconData();

                foreach (double number in viewBox)
                {
                    file.Number(number);
                }

                file.UInt(_gradientData.Count);

                foreach (byte[] gradient in _gradientData)
                {
                    file.Raw(gradient);
                }

                file.UInt(_maskData.Count);

                foreach (byte[] mask in _maskData)
                {
                    file.Raw(mask);
                }

                file.Raw(body.ToArray());
                return file.ToArray();
            }

            /// <summary>The style of <paramref name="element"/>: its painting attributes over the <paramref name="inherited"/> ones.</summary>
            private static Style Derive(Style inherited, XElement element)
            {
                string? Get(string name) => element.Attribute(name)?.Value;

                string? dashes = Get("stroke-dasharray");

                return new Style
                {
                    Fill = Get("fill") ?? inherited.Fill,
                    Stroke = Get("stroke") ?? inherited.Stroke,
                    StrokeWidth = ParseNumber(Get("stroke-width"), inherited.StrokeWidth),
                    LineCap = Get("stroke-linecap") == "round" ? 1 : Get("stroke-linecap") == "square" ? 2 : Get("stroke-linecap") == "butt" ? 0 : inherited.LineCap,
                    LineJoin = Get("stroke-linejoin") == "round" ? 1 : Get("stroke-linejoin") == "bevel" ? 2 : Get("stroke-linejoin") == "miter" ? 0 : inherited.LineJoin,
                    MiterLimit = ParseNumber(Get("stroke-miterlimit"), inherited.MiterLimit),
                    Dashes = dashes != null ? (dashes.Trim() == "none" ? null : ParseNumbers(dashes)) : inherited.Dashes,
                    FillOpacity = ParseNumber(Get("fill-opacity"), inherited.FillOpacity),
                    StrokeOpacity = ParseNumber(Get("stroke-opacity"), inherited.StrokeOpacity),
                    EvenOdd = Get("fill-rule") == "evenodd" ? true : Get("fill-rule") == "nonzero" ? false : inherited.EvenOdd
                };
            }
            private List<byte[]> ReadChildren(XElement parent, Style style)
            {
                List<byte[]> nodes = new List<byte[]>();

                foreach (XElement element in parent.Elements())
                {
                    if (element.Name.Namespace != Svg)
                    {
                        continue;
                    }

                    byte[]? node = Read(element, style);

                    if (node != null)
                    {
                        nodes.Add(node);
                    }
                }

                return nodes;
            }

            private byte[]? Read(XElement element, Style inherited)
            {
                string name = element.Name.LocalName;

                if (name == "defs" || name == "linearGradient" || name == "radialGradient" || name == "mask" || Ignored.Contains(name))
                {
                    return null;
                }

                CheckAttributes(element);
                Style style = Derive(inherited, element);
                List<byte[]> transform = ParseTransform(element.Attribute("transform")?.Value);
                double opacity = ParseNumber(element.Attribute("opacity")?.Value, 1);
                int mask = GetMask(element.Attribute("mask")?.Value);

                IconData data = new IconData();
                int flags = (transform.Count > 0 ? 1 : 0) | (opacity != 1 ? 2 : 0) | (mask >= 0 ? 4 : 0);

                if (name == "g")
                {
                    List<byte[]> children = ReadChildren(element, style);

                    if (children.Count == 0)
                    {
                        return null;
                    }

                    data.Byte('G');
                    data.Byte(flags);
                    WriteNodeHeader(data, transform, opacity, mask, flags);
                    data.UInt(children.Count);

                    foreach (byte[] child in children)
                    {
                        data.Raw(child);
                    }

                    return data.ToArray();
                }

                byte[]? geometry = CreateGeometry(element, style.EvenOdd);

                if (geometry == null)
                {
                    return null;
                }

                // A line has no area to fill.
                Paint fill = name == "line" ? default : CreatePaint(style.Fill, style.FillOpacity);
                Paint stroke = CreatePaint(style.Stroke, style.StrokeOpacity);

                if (style.StrokeWidth <= 0)
                {
                    stroke = default;
                }

                if (fill.IsNone && stroke.IsNone)
                {
                    return null;
                }

                data.Byte('S');
                data.Byte(flags);
                WriteNodeHeader(data, transform, opacity, mask, flags);
                data.Raw(geometry);
                WritePaint(data, fill);
                WritePaint(data, stroke);

                if (!stroke.IsNone)
                {
                    WritePen(data, style);
                }

                return data.ToArray();
            }

            private static void WriteNodeHeader(IconData data, List<byte[]> transform, double opacity, int mask, int flags)
            {
                if ((flags & 1) != 0)
                {
                    WriteTransform(data, transform);
                }

                if ((flags & 2) != 0)
                {
                    data.Number(opacity);
                }

                if ((flags & 4) != 0)
                {
                    data.UInt(mask);
                }
            }

            private static void WriteTransform(IconData data, List<byte[]> transform)
            {
                data.UInt(transform.Count);

                foreach (byte[] op in transform)
                {
                    data.Raw(op);
                }
            }

            private static void WritePaint(IconData data, Paint paint)
            {
                data.Byte((int)paint.Kind);

                switch (paint.Kind)
                {
                    case PaintKind.CurrentColor:
                        data.Number(paint.Opacity);
                        break;
                    case PaintKind.Solid:
                        data.Argb(paint.Argb);
                        break;
                    case PaintKind.Gradient:
                        data.UInt(paint.Gradient);
                        data.Number(paint.Opacity);
                        break;
                }
            }

            private static void WritePen(IconData data, Style style)
            {
                bool dashed = style.Dashes != null && style.Dashes.Length > 0;
                bool miter = style.MiterLimit != 4;
                data.Number(style.StrokeWidth);
                data.Byte(style.LineCap | (style.LineJoin << 2) | (miter ? 16 : 0) | (dashed ? 32 : 0));

                if (miter)
                {
                    data.Number(style.MiterLimit);
                }

                if (dashed)
                {
                    data.UInt(style.Dashes!.Length);

                    foreach (double dash in style.Dashes)
                    {
                        data.Number(dash / style.StrokeWidth);
                    }
                }
            }

            private void CheckAttributes(XElement element)
            {
                foreach (XAttribute attribute in element.Attributes())
                {
                    if (UnsupportedAttributes.Contains(attribute.Name.LocalName))
                    {
                        Warn("The attribute " + attribute.Name.LocalName + " of <" + element.Name.LocalName + "> is not supported and is ignored.");
                    }
                }
            }

            // ---- numbers, colors, transforms ----

            private static double[] ParseNumbers(string text)
            {
                List<double> numbers = new List<double>();
                int i = 0;

                while (i < text.Length)
                {
                    char c = text[i];

                    if (char.IsWhiteSpace(c) || c == ',')
                    {
                        i++;
                        continue;
                    }

                    numbers.Add(ReadNumber(text, ref i));
                }

                return numbers.ToArray();
            }

            internal static double ReadNumber(string text, ref int i)
            {
                int start = i;
                bool seenDot = false;
                bool seenExponent = false;
                char c = text[i];

                if (c == '+' || c == '-')
                {
                    i++;
                }

                while (i < text.Length)
                {
                    c = text[i];

                    if (c >= '0' && c <= '9')
                    {
                        i++;
                    }
                    else if (c == '.' && !seenDot && !seenExponent)
                    {
                        seenDot = true;
                        i++;
                    }
                    else if ((c == 'e' || c == 'E') && !seenExponent)
                    {
                        seenExponent = true;
                        i++;

                        if (i < text.Length && (text[i] == '+' || text[i] == '-'))
                        {
                            i++;
                        }
                    }
                    else
                    {
                        break;
                    }
                }

                if (i == start || !double.TryParse(text.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                {
                    throw new SvgException("Unexpected character '" + text[Math.Min(i, text.Length - 1)] + "' in \"" + text + "\".");
                }

                return value;
            }

            private static double ParseNumber(string? text, double fallback)
            {
                if (text == null || string.IsNullOrWhiteSpace(text))
                {
                    return fallback;
                }

                text = text.Trim();
                bool percent = text.EndsWith("%", StringComparison.Ordinal);

                if (!double.TryParse(percent ? text.Substring(0, text.Length - 1) : text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                {
                    throw new SvgException("\"" + text + "\" is not a number.");
                }

                return percent ? value / 100 : value;
            }

            /// <summary>The colors that Avalonia's Color.Parse reads and ShareX's icons use: #rgb, #argb, #rrggbb and #aarrggbb.</summary>
            private static bool TryParseColor(string text, out byte a, out byte r, out byte g, out byte b)
            {
                a = 255;
                r = g = b = 0;
                text = text.Trim();

                if (text.Length == 0 || text[0] != '#' || !text.Skip(1).All(Uri.IsHexDigit))
                {
                    return false;
                }

                string hex = text.Substring(1);

                if (hex.Length == 3 || hex.Length == 4)
                {
                    hex = string.Concat(hex.Select(c => new string(c, 2)));
                }

                if (hex.Length != 6 && hex.Length != 8)
                {
                    return false;
                }

                int offset = 0;

                if (hex.Length == 8)
                {
                    a = byte.Parse(hex.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    offset = 2;
                }

                r = byte.Parse(hex.Substring(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                g = byte.Parse(hex.Substring(offset + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                b = byte.Parse(hex.Substring(offset + 4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return true;
            }

            private static uint ParseColor(string text, double opacity)
            {
                if (!TryParseColor(text, out byte a, out byte r, out byte g, out byte b))
                {
                    throw new SvgException("The color \"" + text.Trim() + "\" is not supported, use #rgb or #rrggbb.");
                }

                byte alpha = (byte)Math.Round(a * Math.Max(0, Math.Min(1, opacity)));
                return ((uint)alpha << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
            }

            // A mask is drawn as a clip, so each of its shapes either shows or hides: light colors show, dark ones hide.
            private static bool IsLight(string value)
            {
                if (!TryParseColor(value, out _, out byte r, out byte g, out byte b))
                {
                    return true;
                }

                return (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255 >= 0.5;
            }

            /// <summary>The transform functions as data ops, in the order written (the reader multiplies them the way SVG applies them).</summary>
            private List<byte[]> ParseTransform(string? text)
            {
                List<byte[]> ops = new List<byte[]>();

                if (text == null || string.IsNullOrWhiteSpace(text))
                {
                    return ops;
                }

                int i = 0;

                while (i < text.Length)
                {
                    int open = text.IndexOf('(', i);

                    if (open < 0)
                    {
                        break;
                    }

                    int close = text.IndexOf(')', open);

                    if (close < 0)
                    {
                        throw new SvgException("The transform \"" + text + "\" has no closing parenthesis.");
                    }

                    string name = text.Substring(i, open - i).Trim(' ', ',', '\t', '\r', '\n');
                    double[] a = ParseNumbers(text.Substring(open + 1, close - open - 1));
                    IconData op = new IconData();

                    switch (name)
                    {
                        case "translate":
                            op.Byte('t');
                            op.Number(a[0]);
                            op.Number(a.Length > 1 ? a[1] : 0);
                            break;
                        case "scale":
                            op.Byte('s');
                            op.Number(a[0]);
                            op.Number(a.Length > 1 ? a[1] : a[0]);
                            break;
                        case "rotate" when a.Length >= 3:
                            op.Byte('R');
                            op.Number(a[0]);
                            op.Number(a[1]);
                            op.Number(a[2]);
                            break;
                        case "rotate":
                            op.Byte('r');
                            op.Number(a[0]);
                            break;
                        case "matrix":
                            op.Byte('m');

                            for (int n = 0; n < 6; n++)
                            {
                                op.Number(a[n]);
                            }

                            break;
                        default:
                            Warn("The transform " + name + " is not supported and is ignored.");
                            i = close + 1;
                            continue;
                    }

                    ops.Add(op.ToArray());
                    i = close + 1;
                }

                return ops;
            }

            // ---- paints and gradients ----

            private Paint CreatePaint(string value, double opacity)
            {
                value = value.Trim();

                if (value == "none" || opacity <= 0)
                {
                    return default;
                }

                if (value == "currentColor")
                {
                    return new Paint { Kind = PaintKind.CurrentColor, Opacity = opacity };
                }

                if (value.StartsWith("url(#", StringComparison.Ordinal))
                {
                    int end = value.IndexOf(')');
                    string id = value.Substring(5, (end < 0 ? value.Length : end) - 5);
                    return _gradientElements.TryGetValue(id, out XElement? gradient)
                        ? new Paint { Kind = PaintKind.Gradient, Opacity = opacity, Gradient = GetGradient(id, gradient) }
                        : default;
                }

                return new Paint { Kind = PaintKind.Solid, Argb = ParseColor(value, opacity) };
            }

            private int GetGradient(string id, XElement element)
            {
                if (_gradientIndexes.TryGetValue(id, out int index))
                {
                    return index;
                }

                CheckAttributes(element);
                double Number(string attribute, double fallback) => ParseNumber(element.Attribute(attribute)?.Value, fallback);

                IconData data = new IconData();
                bool linear = element.Name.LocalName == "linearGradient";
                data.Byte(linear ? 0 : 1);

                if (linear)
                {
                    data.Number(Number("x1", 0));
                    data.Number(Number("y1", 0));
                    data.Number(Number("x2", 1));
                    data.Number(Number("y2", 0));
                }
                else
                {
                    double cx = Number("cx", .5), cy = Number("cy", .5), r = Number("r", .5);
                    data.Number(cx);
                    data.Number(cy);
                    data.Number(Number("fx", cx));
                    data.Number(Number("fy", cy));
                    data.Number(r);
                }

                List<XElement> stops = element.Elements(Svg + "stop").ToList();
                data.UInt(stops.Count);
                double previous = 0;

                for (int i = 0; i < stops.Count; i++)
                {
                    XElement stop = stops[i];
                    double offset = Math.Max(0, Math.Min(1, ParseNumber(stop.Attribute("offset")?.Value, 0)));
                    double stopOpacity = ParseNumber(stop.Attribute("stop-opacity")?.Value, 1);
                    uint color = ParseColor(stop.Attribute("stop-color")?.Value ?? "#000", stopOpacity);

                    // SVG clamps each offset to at least the one before it.
                    if (i > 0)
                    {
                        offset = Math.Max(offset, previous);
                    }

                    previous = offset;
                    data.Number(offset);
                    data.Argb(color);
                }

                index = _gradientData.Count;
                _gradientData.Add(data.ToArray());
                _gradientIndexes[id] = index;
                return index;
            }

            // ---- masks ----

            /// <summary>
            /// The index of the area a mask shows, used as a clip: its light shapes show what they cover and its dark shapes hide
            /// it, each over the ones before. The mask region is not used, so a mask shows nothing outside its light shapes.
            /// Stored as the shapes in order: the reader combines them (a stroke is widened there, which needs the renderer).
            /// </summary>
            private int GetMask(string? reference)
            {
                if (reference == null || string.IsNullOrWhiteSpace(reference) || reference.Trim() == "none")
                {
                    return -1;
                }

                reference = reference.Trim();
                int end = reference.IndexOf(')');

                if (!reference.StartsWith("url(#", StringComparison.Ordinal) || end < 0 || !_maskElements.TryGetValue(reference.Substring(5, end - 5), out XElement? mask))
                {
                    return -1;
                }

                string id = mask.Attribute("id")!.Value;

                if (_maskIndexes.TryGetValue(id, out int index))
                {
                    return index;
                }

                // Mask contents take the painting properties of the mask's own ancestors.
                Style style = Style.Default;

                foreach (XElement element in mask.AncestorsAndSelf().Reverse())
                {
                    style = Derive(style, element);
                }

                List<byte[]> ops = new List<byte[]>();
                AddMaskShapes(mask, style, new List<byte[]>(), ops);
                IconData data = new IconData();
                data.UInt(ops.Count);

                foreach (byte[] op in ops)
                {
                    data.Raw(op);
                }

                index = _maskData.Count;
                _maskData.Add(data.ToArray());
                _maskIndexes[id] = index;
                return index;
            }

            private void AddMaskShapes(XElement parent, Style inherited, List<byte[]> parentTransform, List<byte[]> ops)
            {
                foreach (XElement element in parent.Elements())
                {
                    string name = element.Name.LocalName;

                    if (element.Name.Namespace != Svg || Ignored.Contains(name))
                    {
                        continue;
                    }

                    Style style = Derive(inherited, element);

                    // In SVG the transform of a parent applies after the transforms of its children: the parent's ops come first.
                    List<byte[]> transform = new List<byte[]>(parentTransform);
                    transform.AddRange(ParseTransform(element.Attribute("transform")?.Value));

                    if (name == "g")
                    {
                        AddMaskShapes(element, style, transform, ops);
                        continue;
                    }

                    if (CreateGeometry(element, style.EvenOdd) is not byte[] geometry)
                    {
                        continue;
                    }

                    if (name != "line" && IsPainted(style.Fill, style.FillOpacity))
                    {
                        ops.Add(MaskShape(geometry, transform, IsLight(style.Fill), null));
                    }

                    if (IsPainted(style.Stroke, style.StrokeOpacity) && style.StrokeWidth > 0)
                    {
                        ops.Add(MaskShape(geometry, transform, IsLight(style.Stroke), style));
                    }
                }
            }

            private static byte[] MaskShape(byte[] geometry, List<byte[]> transform, bool show, Style? stroke)
            {
                IconData data = new IconData();
                data.Byte((show ? 1 : 0) | (stroke != null ? 2 : 0));
                data.Raw(geometry);
                WriteTransform(data, transform);

                if (stroke != null)
                {
                    WritePen(data, stroke);
                }

                return data.ToArray();
            }

            private static bool IsPainted(string value, double opacity) => opacity > 0 && value.Trim() != "none";

            // ---- geometry ----

            private byte[]? CreateGeometry(XElement element, bool evenOdd)
            {
                double Number(string attribute, double fallback = 0) => ParseNumber(element.Attribute(attribute)?.Value, fallback);

                IconData data = new IconData();

                switch (element.Name.LocalName)
                {
                    case "path":
                        string? text = element.Attribute("d")?.Value;

                        if (text == null || string.IsNullOrWhiteSpace(text))
                        {
                            return null;
                        }

                        data.Byte('P');
                        data.Byte(evenOdd ? 1 : 0);
                        new PathCompiler(text).Write(data);
                        data.Byte('.');
                        return data.ToArray();

                    case "rect":
                        double width = Number("width"), height = Number("height");

                        if (width <= 0 || height <= 0)
                        {
                            return null;
                        }

                        double rx = Number("rx", -1), ry = Number("ry", -1);
                        rx = rx < 0 ? Math.Max(ry, 0) : rx;
                        ry = ry < 0 ? rx : ry;
                        data.Byte('R');
                        data.Number(Number("x"));
                        data.Number(Number("y"));
                        data.Number(width);
                        data.Number(height);
                        data.Number(Math.Min(rx, width / 2));
                        data.Number(Math.Min(ry, height / 2));
                        return data.ToArray();

                    case "circle":
                        double r = Number("r");

                        if (r <= 0)
                        {
                            return null;
                        }

                        WriteEllipse(data, Number("cx") - r, Number("cy") - r, r * 2, r * 2);
                        return data.ToArray();

                    case "ellipse":
                        double erx = Number("rx"), ery = Number("ry");

                        if (erx <= 0 || ery <= 0)
                        {
                            return null;
                        }

                        WriteEllipse(data, Number("cx") - erx, Number("cy") - ery, erx * 2, ery * 2);
                        return data.ToArray();

                    case "line":
                        WritePolyline(data, new[] { Number("x1"), Number("y1"), Number("x2"), Number("y2") }, false, evenOdd);
                        return data.ToArray();

                    case "polyline":
                    case "polygon":
                        double[] points = ParseNumbers(element.Attribute("points")?.Value ?? "");

                        if (points.Length < 4)
                        {
                            return null;
                        }

                        WritePolyline(data, points, element.Name.LocalName == "polygon", evenOdd);
                        return data.ToArray();

                    case "svg":
                    default:
                        Warn("The element <" + element.Name.LocalName + "> is not supported and is left out.");
                        return null;
                }
            }

            private static void WriteEllipse(IconData data, double x, double y, double width, double height)
            {
                data.Byte('E');
                data.Number(x);
                data.Number(y);
                data.Number(width);
                data.Number(height);
            }

            private static void WritePolyline(IconData data, double[] points, bool closed, bool evenOdd)
            {
                data.Byte('P');
                data.Byte(evenOdd ? 1 : 0);
                data.Byte('M');
                data.Coordinate(points[0]);
                data.Coordinate(points[1]);

                for (int i = 2; i + 1 < points.Length; i += 2)
                {
                    data.Byte('L');
                    data.Coordinate(points[i]);
                    data.Coordinate(points[i + 1]);
                }

                data.Byte(closed ? 'Z' : 'O');
                data.Byte('.');
            }
        }
    }
}
