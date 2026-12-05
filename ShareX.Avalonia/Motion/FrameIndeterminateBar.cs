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
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace ShareX.AvaloniaUI.Motion;

/// <summary>
/// The indeterminate bar of a progress bar: the two bars that cross it (40% and 60% of its length, as Fluent's template
/// has them, over two seconds on the same 0.4,0,0.6,1 spline), drawn frame by frame
/// (<see cref="TopLevel.RequestAnimationFrame"/>) instead of with key frame animations, and only while
/// <see cref="IsActive"/> and the control is visible: an idle progress bar costs no frame.
/// </summary>
public sealed class FrameIndeterminateBar : Control
{
    private const double Seconds = 2;

    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<FrameIndeterminateBar, IBrush?>(nameof(Fill));

    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        AvaloniaProperty.Register<FrameIndeterminateBar, CornerRadius>(nameof(CornerRadius));

    public static readonly StyledProperty<Orientation> OrientationProperty =
        AvaloniaProperty.Register<FrameIndeterminateBar, Orientation>(nameof(Orientation), Orientation.Horizontal);

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<FrameIndeterminateBar, bool>(nameof(IsActive));

    private readonly Action<TimeSpan> _onFrame;
    private readonly EventHandler<AvaloniaPropertyChangedEventArgs> _onWatchedChanged;
    private readonly List<Visual> _watched = [];
    private TimeSpan? _origin;
    private double _time;
    private bool _requested;

    static FrameIndeterminateBar()
    {
        AffectsRender<FrameIndeterminateBar>(FillProperty, CornerRadiusProperty, OrientationProperty, IsActiveProperty);
    }

    public FrameIndeterminateBar()
    {
        _onFrame = OnFrame;
        _onWatchedChanged = OnWatchedChanged;
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public Orientation Orientation
    {
        get => GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsActiveProperty)
        {
            Request();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Watch();
        Request();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Unwatch();
        _origin = null;
    }

    // The bar shows when it and every parent do: any of them turning visible starts the frames again.
    private void Watch()
    {
        Unwatch();
        _watched.Add(this);
        _watched.AddRange(this.GetVisualAncestors());

        foreach (Visual visual in _watched)
        {
            visual.PropertyChanged += _onWatchedChanged;
        }
    }

    private void Unwatch()
    {
        foreach (Visual visual in _watched)
        {
            visual.PropertyChanged -= _onWatchedChanged;
        }

        _watched.Clear();
    }

    private void OnWatchedChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty)
        {
            Request();
        }
    }

    private void Request()
    {
        if (_requested || !IsActive || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not TopLevel topLevel)
        {
            return;
        }

        _requested = true;
        topLevel.RequestAnimationFrame(_onFrame);
    }

    private void OnFrame(TimeSpan time)
    {
        _requested = false;

        if (!IsActive || !IsEffectivelyVisible)
        {
            _origin = null;
            return;
        }

        _origin ??= time;
        _time = (time - _origin.Value).TotalSeconds % Seconds;
        InvalidateVisual();
        Request();
    }

    public override void Render(DrawingContext context)
    {
        if (!IsActive || Fill is not IBrush fill)
        {
            return;
        }

        bool horizontal = Orientation == Orientation.Horizontal;
        double length = horizontal ? Bounds.Width : Bounds.Height;
        double thickness = horizontal ? Bounds.Height : Bounds.Width;
        double width1 = length * 0.4;
        double width2 = length * 0.6;

        // First bar: -180% to 300% of its width in the first 1.5 s, then it rests at the end.
        double position1 = Segment(_time, 0, 1.5, width1 * -1.8, width1 * 3.0);
        // Second bar: rests at -150% for 0.75 s, then goes to 166% of its width.
        double position2 = Segment(_time, 0.75, 2, width2 * -1.5, width2 * 1.66);

        Draw(context, fill, horizontal, position1, width1, thickness);
        Draw(context, fill, horizontal, position2, width2, thickness);
    }

    private void Draw(DrawingContext context, IBrush fill, bool horizontal, double position, double length, double thickness)
    {
        Rect rect = horizontal ? new Rect(position, 0, length, thickness) : new Rect(0, position, thickness, length);
        context.DrawRectangle(fill, null, new RoundedRect(rect, CornerRadius.TopLeft, CornerRadius.TopRight, CornerRadius.BottomRight, CornerRadius.BottomLeft));
    }

    private static double Segment(double time, double start, double end, double from, double to)
    {
        if (time <= start)
        {
            return from;
        }

        if (time >= end)
        {
            return to;
        }

        return from + ((to - from) * Spline((time - start) / (end - start)));
    }

    /// <summary>The 0.4,0,0.6,1 key spline: the y of the cubic Bezier at the x equal to <paramref name="x"/>.</summary>
    private static double Spline(double x)
    {
        const double x1 = 0.4, y1 = 0, x2 = 0.6, y2 = 1;
        double t = x;

        for (int i = 0; i < 8; i++)
        {
            double error = Bezier(t, x1, x2) - x;
            double slope = (3 * (1 - t) * (1 - t) * x1) + (6 * (1 - t) * t * (x2 - x1)) + (3 * t * t * (1 - x2));

            if (Math.Abs(error) < 1e-6 || Math.Abs(slope) < 1e-6)
            {
                break;
            }

            t -= error / slope;
        }

        return Bezier(Math.Clamp(t, 0, 1), y1, y2);
    }

    private static double Bezier(double t, double p1, double p2)
    {
        double inverse = 1 - t;
        return (3 * inverse * inverse * t * p1) + (3 * inverse * t * t * p2) + (t * t * t);
    }
}
