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

using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ShareX.Icons;
using ShareX.Icons.Compare.Old;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ShareX.Icons.Compare;

public class App : Application
{
}

internal static class Program
{
    private static readonly double[] Sizes = [16, 20, 24, 32, 48];

    private static int Main(string[] args)
    {
        if (args.Length > 1 && args[0] == "trace")
        {
            // Prints what Avalonia's own path parser does with path data, and whether the parsed geometry draws like one made with the same commands.
            AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            new PathMarkupParser(new Trace()).Parse(args[1]);
            Geometry parsed = Geometry.Parse(args[1]);
            Console.WriteLine(parsed.GetType());
            StreamGeometry manual = new();

            using (StreamGeometryContext context = manual.Open())
            {
                context.SetFillRule(FillRule.NonZero);
                context.BeginFigure(new Point(5, 6), true);
                context.LineTo(new Point(7, 6));
                context.LineTo(new Point(8.55, 3.7));
                context.EndFigure(false);
            }

            Rect bounds = new(0, 0, 20, 20);
            Pen pen = new(Brushes.White, 2, null, PenLineCap.Round, PenLineJoin.Round, 4);
            byte[] a = Render(bounds, c => { using (c.PushTransform(Matrix.CreateScale(20 / 24.0, 20 / 24.0))) { c.DrawGeometry(null, pen, parsed); } });
            byte[] b = Render(bounds, c => { using (c.PushTransform(Matrix.CreateScale(20 / 24.0, 20 / 24.0))) { c.DrawGeometry(null, pen, manual); } });
            Console.WriteLine(Differing(a, b));
            return 0;
        }

        if (args.Length > 3 && args[0] == "diff")
        {
            // Prints the pixels that differ for one icon: key, pack and size.
            AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            string folder = FindIconsFolder();
            string name = args[1].Replace('/', '.');
            IconPack pack = Enum.Parse<IconPack>(args[2]);
            double size = double.Parse(args[3]);
            Rect bounds = new(0, 0, size, size);
            IBrush brush = new SolidColorBrush(Color.Parse("#F0F0F0"));
            VectorIcon icon = IconCatalog.Find(args[1], pack)!;
            using FileStream stream = File.OpenRead(Path.Combine(folder, pack.ToString(), name + ".svg"));
            SvgIconDrawing old = SvgIconDrawing.Load(stream);
            byte[] a = Render(bounds, c => icon.Draw(c, bounds, brush, true));
            byte[] b = Render(bounds, c => old.Draw(c, bounds, brush));

            Console.WriteLine("old twice: " + Differing(b, Render(bounds, c => old.Draw(c, bounds, brush))));
            SvgIconDrawing old2;
            using (FileStream stream2 = File.OpenRead(Path.Combine(folder, pack.ToString(), name + ".svg")))
            {
                old2 = SvgIconDrawing.Load(stream2);
            }

            Console.WriteLine("old vs other old instance: " + Differing(b, Render(bounds, c => old2.Draw(c, bounds, brush))));
            Console.WriteLine("new vs new fresh: " + Differing(a, Render(bounds, c => IconCatalog.Find(args[1], pack)!.Draw(c, bounds, brush, true))));

            for (int i = 0; i < a.Length; i += 4)
            {
                if (!a.AsSpan(i, 4).SequenceEqual(b.AsSpan(i, 4)))
                {
                    Console.WriteLine($"({i / 4 % (int)size},{i / 4 / (int)size}) new={string.Join(',', a.Skip(i).Take(4))} old={string.Join(',', b.Skip(i).Take(4))}");
                }
            }

            return 0;
        }
        string root = args.Length > 0 ? args[0] : FindIconsFolder();
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        List<string> keys = [];

        foreach (Type type in new[] { typeof(AppIcons), typeof(ImageEditorIcons), typeof(ImageEffectIcons), typeof(PhotoEditorIcons), typeof(PixelEditorIcons) })
        {
            keys.AddRange(type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!));
        }

        Console.WriteLine($"{keys.Count} icon keys");
        Dictionary<string, OldIcon?> modern = [];
        Dictionary<string, OldIcon?> legacy = [];
        HashSet<string> used = [];

        foreach (string key in keys)
        {
            string name = key.Replace('/', '.');
            modern[key] = Load(Path.Combine(root, "Modern", name + ".svg"), used);
            legacy[key] = Load(Path.Combine(root, "Legacy", name + ".svg"), used);
            legacy[key + "-white"] = Load(Path.Combine(root, "Legacy", name + "-white.svg"), used);
        }

        List<string> orphans = Directory.GetFiles(Path.Combine(root, "Modern"), "*.svg").Concat(Directory.GetFiles(Path.Combine(root, "Legacy"), "*.svg"))
            .Where(f => !used.Contains(f)).Select(f => Path.GetFileName(f)!).ToList();
        Console.WriteLine($"{orphans.Count} svg files have no key: {string.Join(", ", orphans.Take(10))}");

        // Foregrounds: light and dark text, and a translucent one for currentColor at partial opacity.
        (string Name, IBrush Brush, bool? Dark)[] foregrounds =
        [
            ("light/dark", new SolidColorBrush(Color.Parse("#F0F0F0")), true),
            ("dark/light", new SolidColorBrush(Color.Parse("#202020")), false),
            ("light/null", new SolidColorBrush(Color.Parse("#E0E0E0")), null),
            ("dark/null", new SolidColorBrush(Color.Parse("#303030")), null),
            ("accent/null", new ImmutableSolidColorBrush(Color.FromArgb(200, 30, 120, 220)), null),
            ("gradient/light", new LinearGradientBrush { GradientStops = { new GradientStop(Colors.Red, 0), new GradientStop(Colors.Blue, 1) } }, true)
        ];

        int compared = 0, mismatches = 0, missing = 0, selfMismatches = 0;
        List<string> failures = [];

        foreach (string key in keys)
        {
            foreach (IconPack pack in new[] { IconPack.Modern, IconPack.Legacy })
            {
                VectorIcon? icon = IconCatalog.Find(key, pack);
                OldIcon? expected = OldFind(key, pack, modern, legacy);

                if (icon == null || expected == null)
                {
                    if (icon != null || expected != null)
                    {
                        missing++;
                        failures.Add($"{pack} {key}: new={(icon == null ? "none" : "icon")} old={(expected == null ? "none" : "icon")}");
                    }

                    continue;
                }

                if (Math.Abs(icon.GridSize - expected.GridSize) > 0)
                {
                    mismatches++;
                    failures.Add($"{pack} {key}: grid {icon.GridSize} vs {expected.GridSize}");
                }

                foreach ((string fgName, IBrush brush, bool? dark) in foregrounds)
                {
                    foreach (double size in Sizes)
                    {
                        foreach (Rect bounds in new[] { new Rect(0, 0, size, size), new Rect(0, 0, size * 1.5, size) })
                        {
                            compared++;
                            byte[] a = Render(bounds, context => icon.Draw(context, bounds, brush, dark));
                            byte[] b = Render(bounds, context => expected.Draw(context, bounds, brush, dark));
                            selfMismatches += a.AsSpan().SequenceEqual(Render(bounds, context => icon.Draw(context, bounds, brush, dark))) ? 0 : 1;

                            if (!a.AsSpan().SequenceEqual(b))
                            {
                                mismatches++;
                                failures.Add($"{pack} {key} fg={fgName} bounds={bounds.Width}x{bounds.Height}: {Differing(a, b)}");

                                if (failures.Count < 40)
                                {
                                    Save(Path.Combine(Path.GetTempPath(), "iconcmp"), $"{pack}.{key.Replace('/', '.')}.{fgName.Replace('/', '-')}.{bounds.Width}", a, b, bounds);
                                }
                            }
                        }
                    }
                }
            }
        }

        // Flags.
        int flags = 0;

        foreach (string file in Directory.GetFiles(Path.Combine(root, "Flags"), "*.svg"))
        {
            string code = Path.GetFileNameWithoutExtension(file);
            FlagImage? flag = FlagImage.Find(code);
            using FileStream stream = File.OpenRead(file);
            OldSvgImage old = OldSvgImage.Load(stream);

            if (flag == null)
            {
                missing++;
                failures.Add($"flag {code} missing");
                continue;
            }

            foreach (Size size in new[] { new Size(16, 12), new Size(32, 24), new Size(64, 48), new Size(40, 40) })
            {
                flags++;
                Rect bounds = new(size);
                byte[] a = Render(bounds, context => flag.Draw(context, new Rect(flag.Size), bounds));
                byte[] b = Render(bounds, context => old.Draw(context, new Rect(old.Size), bounds));

                if (!a.AsSpan().SequenceEqual(b))
                {
                    mismatches++;
                    failures.Add($"flag {code} {size}: {Differing(a, b)}");
                }
            }
        }

        Console.WriteLine($"{compared} icon renders and {flags} flag renders compared, {mismatches} mismatches, {missing} missing, {selfMismatches} renders of the compiled icon that differ from a second render of itself");

        // One line per icon, with its first failing render.
        List<string> first = failures.GroupBy(f => string.Join(' ', f.Split(' ').Take(2))).Select(g => g.First()).ToList();
        Console.WriteLine($"{first.Count} icons or flags differ");

        foreach (string failure in first.Take(100))
        {
            Console.WriteLine(failure);
        }

        return mismatches + missing == 0 ? 0 : 1;
    }

    private sealed class Trace : IGeometryContext
    {
        public void Dispose()
        {
        }

        public void ArcTo(Point point, Size size, double rotationAngle, bool isLargeArc, SweepDirection sweepDirection, bool isStroked) =>
            Console.WriteLine($"A {point} {size} {rotationAngle} large={isLargeArc} {sweepDirection} stroked={isStroked}");

        public void BeginFigure(Point startPoint, bool isFilled) => Console.WriteLine($"M {startPoint} filled={isFilled}");

        public void CubicBezierTo(Point controlPoint1, Point controlPoint2, Point endPoint, bool isStroked) =>
            Console.WriteLine($"C {controlPoint1} {controlPoint2} {endPoint}");

        public void QuadraticBezierTo(Point controlPoint, Point endPoint, bool isStroked) => Console.WriteLine($"Q {controlPoint} {endPoint}");

        public void LineTo(Point point, bool isStroked) => Console.WriteLine($"L {point}");

        public void EndFigure(bool isClosed) => Console.WriteLine($"End closed={isClosed}");

        public void SetFillRule(FillRule fillRule) => Console.WriteLine($"Fill {fillRule}");
    }

    private static string FindIconsFolder()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (string? dir = start; dir != null; dir = Path.GetDirectoryName(dir))
            {
                if (Directory.Exists(Path.Combine(dir, "ShareX.Icons", "Modern")))
                {
                    return Path.Combine(dir, "ShareX.Icons");
                }
            }
        }

        throw new DirectoryNotFoundException("Pass the ShareX.Icons folder as the argument.");
    }

    private static OldIcon? Load(string path, HashSet<string> used)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        used.Add(path);
        using FileStream stream = File.OpenRead(path);
        return new OldIcon(SvgIconDrawing.Load(stream));
    }

    // The rules of ModernIcons, LegacyIcons and IconCatalog before the icons were compiled.
    private static OldIcon? OldFind(string key, IconPack pack, Dictionary<string, OldIcon?> modern, Dictionary<string, OldIcon?> legacy)
    {
        if (modern[key] is not OldIcon icon)
        {
            return null;
        }

        if (pack == IconPack.Legacy && !IsModernOnly(key) && legacy[key] is OldIcon light)
        {
            return new OldIcon(light.Drawing, legacy[key + "-white"]?.Drawing, icon.Drawing.Width);
        }

        return icon;
    }

    private static bool IsModernOnly(string key) =>
        key.StartsWith("app/caption-", StringComparison.Ordinal) || key.StartsWith("photo-editor/", StringComparison.Ordinal) || key.StartsWith("pixel-editor/", StringComparison.Ordinal);

    private static byte[] Render(Rect bounds, Action<DrawingContext> draw)
    {
        PixelSize pixels = new((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height));
        using RenderTargetBitmap bitmap = new(pixels);

        using (DrawingContext context = bitmap.CreateDrawingContext())
        {
            draw(context);
        }

        int stride = pixels.Width * 4;
        byte[] bytes = new byte[stride * pixels.Height];
        GCHandle handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);

        try
        {
            bitmap.CopyPixels(new PixelRect(pixels), handle.AddrOfPinnedObject(), bytes.Length, stride);
        }
        finally
        {
            handle.Free();
        }

        return bytes;
    }

    private static string Differing(byte[] a, byte[] b) =>
        $"{a.Zip(b).Count(pair => pair.First != pair.Second)} bytes differ (max {a.Zip(b).Max(pair => Math.Abs(pair.First - pair.Second))})";

    private static void Save(string folder, string name, byte[] a, byte[] b, Rect bounds)
    {
        Directory.CreateDirectory(folder);
        Write(Path.Combine(folder, name + ".new.png"), bounds, a);
        Write(Path.Combine(folder, name + ".old.png"), bounds, b);
    }

    private static void Write(string path, Rect bounds, byte[] bytes)
    {
        PixelSize pixels = new((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height));
        using WriteableBitmap bitmap = new(pixels, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

        using (ILockedFramebuffer buffer = bitmap.Lock())
        {
            Marshal.Copy(bytes, 0, buffer.Address, bytes.Length);
        }

        bitmap.Save(path);
    }

    private sealed class OldIcon(SvgIconDrawing drawing, SvgIconDrawing? dark = null, double? grid = null)
    {
        public SvgIconDrawing Drawing { get; } = drawing;

        public double GridSize { get; } = grid ?? drawing.Width;

        public void Draw(DrawingContext context, Rect bounds, IBrush foreground, bool? darkTheme)
        {
            SvgIconDrawing chosen = dark != null && (darkTheme ?? IsLight(foreground)) ? dark : drawing;
            chosen.Draw(context, bounds, foreground);
        }

        private static bool IsLight(IBrush brush)
        {
            if (brush is not ISolidColorBrush { Color: Color color })
            {
                return false;
            }

            return (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255 > 0.5;
        }
    }
}
