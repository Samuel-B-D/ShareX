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
using Avalonia.Media;
using Avalonia.Media.Immutable;
using System.Buffers.Binary;

namespace ShareX.Icons;

/// <summary>
/// An icon made from its compiled data: the SVG file as ShareX.Roslyn's IconGenerator compiled it at build time (see
/// <c>IconData</c> there for the format). Nothing is parsed at run time: the reader walks the data in place, in the
/// assembly's read-only data, and makes the Avalonia objects the icon is drawn with (geometries, brushes, pens), once.
/// <c>currentColor</c> is drawn in the Foreground the icon is drawn with.
/// </summary>
internal sealed class IconDrawing
{
    private readonly Node[] _nodes;

    private IconDrawing(double width, double height, Node[] nodes)
    {
        Width = width;
        Height = height;
        _nodes = nodes;
    }

    public double Width { get; }

    public double Height { get; }

    /// <summary>The icon of <paramref name="data"/>, or null if it is empty, which is what a pack returns for a file it does not have.</summary>
    public static IconDrawing? Read(ReadOnlySpan<byte> data) => data.IsEmpty ? null : new Reader(data).Read();

    /// <summary>Draws the icon centered in the largest area of its own shape that fits <paramref name="bounds"/>.</summary>
    public void Draw(DrawingContext context, Rect bounds, IBrush currentColor)
    {
        double scale = Math.Min(bounds.Width / Width, bounds.Height / Height);
        Matrix transform = Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(
            bounds.X + (bounds.Width - Width * scale) / 2,
            bounds.Y + (bounds.Height - Height * scale) / 2);

        using (context.PushTransform(transform))
        {
            foreach (Node node in _nodes)
            {
                node.Draw(context, currentColor);
            }
        }
    }

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private static ReadOnlySpan<double> Powers => [1, 10, 100, 1000, 10000, 100000, 1000000];

        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;
        private GradientDefinition[] _gradients = [];
        private Geometry[] _masks = [];

        public IconDrawing Read()
        {
            double x = Number(), y = Number(), width = Number(), height = Number();

            _gradients = new GradientDefinition[(int)VarUInt()];

            for (int i = 0; i < _gradients.Length; i++)
            {
                _gradients[i] = ReadGradient();
            }

            _masks = new Geometry[(int)VarUInt()];

            for (int i = 0; i < _masks.Length; i++)
            {
                _masks[i] = ReadMask();
            }

            Node[] nodes = ReadNodes();

            if (x != 0 || y != 0)
            {
                nodes = [new Group(Matrix.CreateTranslation(-x, -y), 1, nodes, null)];
            }

            return new IconDrawing(width, height, nodes);
        }

        private Node[] ReadNodes()
        {
            Node[] nodes = new Node[(int)VarUInt()];

            for (int i = 0; i < nodes.Length; i++)
            {
                nodes[i] = ReadNode();
            }

            return nodes;
        }

        private Node ReadNode()
        {
            char kind = (char)Byte();
            int flags = Byte();
            Matrix transform = (flags & 1) != 0 ? ReadTransform() : Matrix.Identity;
            double opacity = (flags & 2) != 0 ? Number() : 1;
            Geometry? clip = (flags & 4) != 0 ? _masks[(int)VarUInt()] : null;

            switch (kind)
            {
                case 'G':
                    return new Group(transform, opacity, ReadNodes(), clip) { IsPlain = flags == 0 };

                case 'S':
                    Geometry geometry = ReadGeometry();
                    Paint fill = ReadPaint(), stroke = ReadPaint();
                    PenSpec? pen = stroke.IsNone ? null : ReadPen();
                    return new Shape(geometry, fill, stroke, pen, transform, opacity, clip) { IsPlain = flags == 0 };

                default:
                    throw new FormatException($"Icon data: unknown node at {_position - 2}.");
            }
        }

        private Geometry ReadGeometry()
        {
            switch ((char)Byte())
            {
                case 'R':
                    double x = Number(), y = Number(), width = Number(), height = Number(), rx = Number(), ry = Number();
                    return new RectangleGeometry(new Rect(x, y, width, height), rx, ry);

                case 'E':
                    return new EllipseGeometry(new Rect(Number(), Number(), Number(), Number()));

                case 'P':
                    StreamGeometry geometry = new();

                    using (StreamGeometryContext context = geometry.Open())
                    {
                        context.SetFillRule(Byte() == 1 ? FillRule.EvenOdd : FillRule.NonZero);

                        for (char op; (op = (char)Byte()) != '.';)
                        {
                            switch (op)
                            {
                                case 'M':
                                    context.BeginFigure(ReadPoint(), isFilled: true);
                                    break;

                                case 'L':
                                    context.LineTo(ReadPoint());
                                    break;

                                case 'C':
                                    context.CubicBezierTo(ReadPoint(), ReadPoint(), ReadPoint());
                                    break;

                                case 'Q':
                                    context.QuadraticBezierTo(ReadPoint(), ReadPoint());
                                    break;

                                case 'A':
                                    Point to = ReadPoint();
                                    Size size = new(Number(), Number());
                                    double angle = Number();
                                    int flags = Byte();
                                    context.ArcTo(to, size, angle, (flags & 1) != 0, (flags & 2) != 0 ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
                                    break;

                                case 'Z':
                                    context.EndFigure(isClosed: true);
                                    break;

                                case 'O':
                                    context.EndFigure(isClosed: false);
                                    break;

                                default:
                                    throw new FormatException($"Icon data: unknown path command at {_position - 1}.");
                            }
                        }
                    }

                    return geometry;

                default:
                    throw new FormatException($"Icon data: unknown geometry at {_position - 1}.");
            }
        }

        private Paint ReadPaint()
        {
            switch (Byte())
            {
                case 0:
                    return Paint.None;

                case 1:
                    return new Paint(null, Number(), UsesCurrentColor: true);

                case 2:
                    return new Paint(new ImmutableSolidColorBrush(ReadColor()), 1, UsesCurrentColor: false);

                case 3:
                    GradientDefinition gradient = _gradients[(int)VarUInt()];
                    return new Paint(gradient.Create(Number()), 1, UsesCurrentColor: false);

                default:
                    throw new FormatException($"Icon data: unknown paint at {_position - 1}.");
            }
        }

        private PenSpec ReadPen()
        {
            double width = Number();
            int flags = Byte();
            double miterLimit = (flags & 16) != 0 ? Number() : 4;
            double[]? dashes = null;

            if ((flags & 32) != 0)
            {
                dashes = new double[(int)VarUInt()];

                for (int i = 0; i < dashes.Length; i++)
                {
                    dashes[i] = Number();
                }
            }

            // The data's own numbers (as written by the IconGenerator), not the enums' values.
            PenLineCap cap = (flags & 3) switch { 1 => PenLineCap.Round, 2 => PenLineCap.Square, _ => PenLineCap.Flat };
            PenLineJoin join = ((flags >> 2) & 3) switch { 1 => PenLineJoin.Round, 2 => PenLineJoin.Bevel, _ => PenLineJoin.Miter };
            return new PenSpec(width, cap, join, miterLimit, dashes);
        }

        private GradientDefinition ReadGradient()
        {
            bool linear = Byte() == 0;
            double[] values = new double[linear ? 4 : 5];

            for (int i = 0; i < values.Length; i++)
            {
                values[i] = Number();
            }

            int count = (int)VarUInt();
            GradientStop[] stops = new GradientStop[count];

            for (int i = 0; i < count; i++)
            {
                double offset = Number();
                stops[i] = new GradientStop(ReadColor(), offset);
            }

            return new GradientDefinition(linear, values, stops);
        }

        /// <summary>
        /// The area a mask shows, used as a clip: its light shapes show what they cover and its dark shapes hide it, each over
        /// the ones before. The mask region is not used, so a mask shows nothing outside its light shapes.
        /// </summary>
        private Geometry ReadMask()
        {
            Geometry? area = null;

            for (int i = 0, count = (int)VarUInt(); i < count; i++)
            {
                int flags = Byte();
                Geometry part = ReadGeometry();
                Matrix transform = ReadTransform();

                if ((flags & 2) != 0)
                {
                    part = part.GetWidenedGeometry(ReadPen().Create(Brushes.Black));
                }

                area = CombineMaskArea(area, part, transform, (flags & 1) != 0);
            }

            return area ?? new RectangleGeometry(default);
        }

        private static Geometry? CombineMaskArea(Geometry? area, Geometry part, Matrix transform, bool show)
        {
            if (!transform.IsIdentity)
            {
                part.Transform = new MatrixTransform(transform);
            }

            if (show)
            {
                return area == null ? part : new CombinedGeometry(GeometryCombineMode.Union, area, part);
            }

            return area == null ? null : new CombinedGeometry(GeometryCombineMode.Exclude, area, part);
        }

        /// <summary>The transform functions in the order written in the SVG: the one written last applies to the shape first.</summary>
        private Matrix ReadTransform()
        {
            Matrix result = Matrix.Identity;

            for (int i = 0, count = (int)VarUInt(); i < count; i++)
            {
                Matrix m;

                switch ((char)Byte())
                {
                    case 't':
                        m = Matrix.CreateTranslation(Number(), Number());
                        break;

                    case 's':
                        m = Matrix.CreateScale(Number(), Number());
                        break;

                    case 'r':
                        m = Matrix.CreateRotation(Number() * Math.PI / 180);
                        break;

                    case 'R':
                        double angle = Number(), cx = Number(), cy = Number();
                        m = Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateRotation(angle * Math.PI / 180) * Matrix.CreateTranslation(cx, cy);
                        break;

                    case 'm':
                        m = new Matrix(Number(), Number(), Number(), Number(), Number(), Number());
                        break;

                    default:
                        throw new FormatException($"Icon data: unknown transform at {_position - 1}.");
                }

                result = m * result;
            }

            return result;
        }

        private Point ReadPoint() => new(Number(), Number());

        private byte Byte() => _data[_position++];

        private Color ReadColor()
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(_data[_position..]);
            _position += 4;
            return Avalonia.Media.Color.FromUInt32(value);
        }

        private ulong VarUInt()
        {
            ulong value = 0;

            for (int shift = 0; ; shift += 7)
            {
                byte b = _data[_position++];
                value |= (ulong)(b & 0x7F) << shift;

                if (b < 0x80)
                {
                    return value;
                }
            }
        }

        // The decimal text's own double (scaled / 10^d), or the double itself.
        private double Number()
        {
            ulong value = VarUInt();
            int decimals = (int)(value & 7);

            if (decimals == 7)
            {
                double result = BinaryPrimitives.ReadDoubleLittleEndian(_data[_position..]);
                _position += 8;
                return result;
            }

            long scaled = (long)(value >> 4) ^ -(long)((value >> 3) & 1);
            return decimals == 0 ? scaled : scaled / Powers[decimals];
        }
    }

    private sealed record PenSpec(double Width, PenLineCap LineCap, PenLineJoin LineJoin, double MiterLimit, double[]? Dashes)
    {
        public Pen Create(IBrush brush) => new(brush, Width, Dashes is { Length: > 0 } ? new ImmutableDashStyle(Dashes, 0) : null, LineCap, LineJoin, MiterLimit);
    }

    /// <summary>A gradient of the file, made into a brush for each use, since the paint's opacity is the brush's.</summary>
    private sealed class GradientDefinition(bool linear, double[] values, GradientStop[] stops)
    {
        public IBrush Create(double opacity)
        {
            GradientStops gradientStops = [.. stops.Select(stop => new GradientStop(stop.Color, stop.Offset))];

            if (linear)
            {
                return new LinearGradientBrush
                {
                    GradientStops = gradientStops,
                    Opacity = opacity,
                    StartPoint = new RelativePoint(values[0], values[1], RelativeUnit.Relative),
                    EndPoint = new RelativePoint(values[2], values[3], RelativeUnit.Relative)
                }.ToImmutable();
            }

            return new RadialGradientBrush
            {
                GradientStops = gradientStops,
                Opacity = opacity,
                Center = new RelativePoint(values[0], values[1], RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(values[2], values[3], RelativeUnit.Relative),
                RadiusX = new RelativeScalar(values[4], RelativeUnit.Relative),
                RadiusY = new RelativeScalar(values[4], RelativeUnit.Relative)
            }.ToImmutable();
        }
    }

    /// <summary>How a shape is filled or stroked: a brush, or the Foreground at an opacity for currentColor.</summary>
    private sealed record Paint(IBrush? Brush, double Opacity, bool UsesCurrentColor)
    {
        public static readonly Paint None = new(null, 0, false);

        public bool IsNone => Brush == null && !UsesCurrentColor;

        public IBrush? Resolve(IBrush currentColor)
        {
            if (!UsesCurrentColor)
            {
                return Brush;
            }

            if (Opacity >= 1)
            {
                return currentColor;
            }

            return currentColor is ISolidColorBrush solid
                ? new ImmutableSolidColorBrush(solid.Color, solid.Opacity * Opacity)
                : currentColor;
        }
    }

    /// <summary>An element with its transform, opacity and the area of its mask, if it has one.</summary>
    private abstract class Node(Matrix transform, double opacity, Geometry? clip)
    {
        /// <summary>No transform, opacity below 1 or mask: the element is drawn as it is.</summary>
        public bool IsPlain { get; init; }

        public void Draw(DrawingContext context, IBrush currentColor)
        {
            if (IsPlain)
            {
                DrawContent(context, currentColor);
                return;
            }

            using (context.PushTransform(transform))
            using (context.PushOpacity(opacity))
            {
                if (clip == null)
                {
                    DrawContent(context, currentColor);
                    return;
                }

                using (context.PushGeometryClip(clip))
                {
                    DrawContent(context, currentColor);
                }
            }
        }

        protected abstract void DrawContent(DrawingContext context, IBrush currentColor);
    }

    private sealed class Group(Matrix transform, double opacity, Node[] children, Geometry? clip) : Node(transform, opacity, clip)
    {
        protected override void DrawContent(DrawingContext context, IBrush currentColor)
        {
            foreach (Node child in children)
            {
                child.Draw(context, currentColor);
            }
        }
    }

    private sealed class Shape(Geometry geometry, Paint fill, Paint stroke, PenSpec? penSpec, Matrix transform, double opacity, Geometry? clip)
        : Node(transform, opacity, clip)
    {
        private IPen? _pen;

        protected override void DrawContent(DrawingContext context, IBrush currentColor)
        {
            if (!fill.IsNone)
            {
                context.DrawGeometry(fill.Resolve(currentColor), null, geometry);
            }

            if (!stroke.IsNone && penSpec != null)
            {
                IPen pen = stroke.UsesCurrentColor
                    ? penSpec.Create(stroke.Resolve(currentColor)!)
                    : _pen ??= penSpec.Create(stroke.Brush!);
                context.DrawGeometry(null, pen, geometry);
            }
        }
    }
}
