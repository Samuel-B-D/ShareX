namespace ShareX.ThemeCompiler;

using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;

using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;

/// <summary>
/// The recording geometry backend: Avalonia's headless render interface, except that every stream geometry built
/// (path data parsed or compiled by the XAML, StreamGeometry.Open) is also recorded as drawing commands, which the theme
/// DLL keeps as static data (the host replays them: Theming/ThemeHost.cs, Geometry). The format: a fill rule byte (1
/// even-odd), then commands, each a byte and its doubles (little-endian): M x y (a filled figure begins), m x y (not
/// filled), L x y, C x1 y1 x2 y2 x y, Q x1 y1 x y, A x y width height rotation and a flags byte (1 large arc, 2
/// clockwise), Z (the figure ends closed), O (open); '.' ends it.
/// </summary>
internal static class Recording
{
    private static readonly ConditionalWeakTable<IGeometryImpl, byte[]> Recorded = new();

    public static void Start()
    {
        // AvaloniaLocator's members are private API (not in the reference assembly): reached by reflection.
        const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var current = typeof(AvaloniaLocator).GetProperty("Current", Static)!.GetValue(null)!;
        var inner = current.GetType().GetMethod("GetService", Instance, [typeof(Type)])!.Invoke(current, [typeof(IPlatformRenderInterface)]) as IPlatformRenderInterface
            ?? throw new InvalidOperationException("No render interface.");
        var proxy = DispatchProxy.Create<IPlatformRenderInterface, RenderInterface>();
        ((RenderInterface)(object)proxy).Inner = inner;
        var mutable = typeof(AvaloniaLocator).GetProperty("CurrentMutable", Static)!.GetValue(null)!;
        var helper = typeof(AvaloniaLocator).GetMethod("Bind", Instance)!.MakeGenericMethod(typeof(IPlatformRenderInterface)).Invoke(mutable, null)!;
        helper.GetType().GetMethod("ToConstant", Instance)!.MakeGenericMethod(typeof(IPlatformRenderInterface)).Invoke(helper, [proxy]);
    }

    /// <summary>The commands of a stream geometry, or null when it was not recorded.</summary>
    public static byte[]? Of(StreamGeometry geometry)
    {
        var impl = typeof(StreamGeometry).GetField("_impl", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(geometry) as IGeometryImpl;
        return impl is not null && Recorded.TryGetValue(impl, out var data) ? data : null;
    }

    public class RenderInterface : DispatchProxy
    {
        public IPlatformRenderInterface Inner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var result = method!.Invoke(this.Inner, args);
            if (method.Name == "CreateStreamGeometryBuilder")
            {
                if (args is [not null, ..])
                {
                    throw new ThemeException("a stream geometry opened again (StreamGeometry.Open on one already built) is not supported");
                }

                return new Builder((IStreamGeometryBuilder)result!);
            }

            return result;
        }
    }

    private sealed class Builder(IStreamGeometryBuilder inner) : IStreamGeometryBuilder
    {
        private readonly BinaryWriter writer = new(new MemoryStream());
        private byte fillRule;

        public void ArcTo(Point point, Size size, double rotationAngle, bool isLargeArc, SweepDirection sweepDirection, bool isStroked = true)
        {
            Stroked(isStroked);
            this.writer.Write((byte)'A');
            this.writer.Write(point.X);
            this.writer.Write(point.Y);
            this.writer.Write(size.Width);
            this.writer.Write(size.Height);
            this.writer.Write(rotationAngle);
            this.writer.Write((byte)((isLargeArc ? 1 : 0) | (sweepDirection == SweepDirection.Clockwise ? 2 : 0)));
            inner.ArcTo(point, size, rotationAngle, isLargeArc, sweepDirection, isStroked);
        }

        public void BeginFigure(Point startPoint, bool isFilled = true)
        {
            this.writer.Write((byte)(isFilled ? 'M' : 'm'));
            this.writer.Write(startPoint.X);
            this.writer.Write(startPoint.Y);
            inner.BeginFigure(startPoint, isFilled);
        }

        public void CubicBezierTo(Point controlPoint1, Point controlPoint2, Point endPoint, bool isStroked = true)
        {
            Stroked(isStroked);
            this.writer.Write((byte)'C');
            this.writer.Write(controlPoint1.X);
            this.writer.Write(controlPoint1.Y);
            this.writer.Write(controlPoint2.X);
            this.writer.Write(controlPoint2.Y);
            this.writer.Write(endPoint.X);
            this.writer.Write(endPoint.Y);
            inner.CubicBezierTo(controlPoint1, controlPoint2, endPoint, isStroked);
        }

        public void QuadraticBezierTo(Point controlPoint, Point endPoint, bool isStroked = true)
        {
            Stroked(isStroked);
            this.writer.Write((byte)'Q');
            this.writer.Write(controlPoint.X);
            this.writer.Write(controlPoint.Y);
            this.writer.Write(endPoint.X);
            this.writer.Write(endPoint.Y);
            inner.QuadraticBezierTo(controlPoint, endPoint, isStroked);
        }

        public void LineTo(Point point, bool isStroked = true)
        {
            Stroked(isStroked);
            this.writer.Write((byte)'L');
            this.writer.Write(point.X);
            this.writer.Write(point.Y);
            inner.LineTo(point, isStroked);
        }

        public void EndFigure(bool isClosed)
        {
            this.writer.Write((byte)(isClosed ? 'Z' : 'O'));
            inner.EndFigure(isClosed);
        }

        public void SetFillRule(FillRule fillRule)
        {
            this.fillRule = (byte)(fillRule == FillRule.EvenOdd ? 1 : 0);
            inner.SetFillRule(fillRule);
        }

        public IGeometryImpl ToGeometry()
        {
            var impl = inner.ToGeometry();
            this.writer.Write((byte)'.');
            this.writer.Flush();
            var commands = ((MemoryStream)this.writer.BaseStream).ToArray();
            var data = new byte[commands.Length + 1];
            data[0] = this.fillRule;
            commands.CopyTo(data, 1);
            Recorded.AddOrUpdate(impl, data);
            return impl;
        }

        public void Dispose()
        {
            this.writer.Dispose();
            inner.Dispose();
        }

        private static void Stroked(bool isStroked)
        {
            if (!isStroked)
            {
                throw new ThemeException("a geometry segment that is not stroked is not supported");
            }
        }
    }
}
