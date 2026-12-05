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
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.VisualTree;

namespace ShareX.AvaloniaUI.Motion;

/// <summary>The properties of a control <see cref="FrameTransitions"/> eases (CanvasLeft is Canvas.Left) when a style or the code changes them.</summary>
[Flags]
public enum FrameTransitionTargets
{
    None = 0,
    Opacity = 1,
    Width = 2,
    RenderTransform = 4,
    CanvasLeft = 8
}

/// <summary>
/// What <c>Transitions</c> did, without Avalonia's animation system: when <see cref="Targets"/> of a control change (a
/// style class toggled, a value set), it moves from the old value to the new one over <see cref="Duration"/>, one step
/// for every frame drawn (<see cref="FrameTween"/>), linear or eased out (<see cref="EaseOut"/>). Opacity and Width are
/// numbers, RenderTransform is a transform written as operations (translateX(18px), rotate(45deg): the same operations
/// on both sides). A change that comes while a move runs is taken once that move ends. The control moves only once
/// loaded, so a value set while the window opens does not.
/// <see cref="FadeInDuration"/> fades a control in from 0 each time it joins a window.
/// </summary>
public sealed class FrameTransitions
{
    private const int OpacitySlot = 0;
    private const int WidthSlot = 1;
    private const int RenderTransformSlot = 2;
    private const int FadeInSlot = 3;
    private const int CanvasLeftSlot = 4;

    public static readonly AttachedProperty<FrameTransitionTargets> TargetsProperty =
        AvaloniaProperty.RegisterAttached<FrameTransitions, Control, FrameTransitionTargets>("Targets");

    public static readonly AttachedProperty<TimeSpan> DurationProperty =
        AvaloniaProperty.RegisterAttached<FrameTransitions, Control, TimeSpan>("Duration", TimeSpan.FromMilliseconds(200));

    public static readonly AttachedProperty<bool> EaseOutProperty =
        AvaloniaProperty.RegisterAttached<FrameTransitions, Control, bool>("EaseOut");

    public static readonly AttachedProperty<TimeSpan> FadeInDurationProperty =
        AvaloniaProperty.RegisterAttached<FrameTransitions, Control, TimeSpan>("FadeInDuration");

    private static readonly AttachedProperty<Slots?> SlotsProperty =
        AvaloniaProperty.RegisterAttached<FrameTransitions, Control, Slots?>("Slots");

    static FrameTransitions()
    {
        TargetsProperty.Changed.AddClassHandler<Control>(OnTargetsChanged);
        FadeInDurationProperty.Changed.AddClassHandler<Control>(OnFadeInDurationChanged);
    }

    private FrameTransitions()
    {
    }

    public static FrameTransitionTargets GetTargets(Control control) => control.GetValue(TargetsProperty);
    public static void SetTargets(Control control, FrameTransitionTargets value) => control.SetValue(TargetsProperty, value);
    public static TimeSpan GetDuration(Control control) => control.GetValue(DurationProperty);
    public static void SetDuration(Control control, TimeSpan value) => control.SetValue(DurationProperty, value);
    public static bool GetEaseOut(Control control) => control.GetValue(EaseOutProperty);
    public static void SetEaseOut(Control control, bool value) => control.SetValue(EaseOutProperty, value);
    public static TimeSpan GetFadeInDuration(Control control) => control.GetValue(FadeInDurationProperty);
    public static void SetFadeInDuration(Control control, TimeSpan value) => control.SetValue(FadeInDurationProperty, value);

    private static void OnTargetsChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        control.PropertyChanged -= OnControlPropertyChanged;

        if (e.GetNewValue<FrameTransitionTargets>() != FrameTransitionTargets.None)
        {
            control.PropertyChanged += OnControlPropertyChanged;
        }
    }

    private static void OnControlPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // Our own steps come with the Animation priority; the style or code value that ends the move comes after it.
        if (sender is not Control control || e.Priority == BindingPriority.Animation || !control.IsLoaded)
        {
            return;
        }

        FrameTransitionTargets targets = GetTargets(control);

        if (e.Property == Visual.OpacityProperty && targets.HasFlag(FrameTransitionTargets.Opacity))
        {
            MoveNumber(control, OpacitySlot, Visual.OpacityProperty, e);
        }
        else if (e.Property == Layoutable.WidthProperty && targets.HasFlag(FrameTransitionTargets.Width))
        {
            MoveNumber(control, WidthSlot, Layoutable.WidthProperty, e);
        }
        else if (e.Property == Canvas.LeftProperty && targets.HasFlag(FrameTransitionTargets.CanvasLeft))
        {
            MoveNumber(control, CanvasLeftSlot, Canvas.LeftProperty, e);
        }
        else if (e.Property == Visual.RenderTransformProperty && targets.HasFlag(FrameTransitionTargets.RenderTransform))
        {
            MoveTransform(control, e);
        }
    }

    private static void MoveNumber(Control control, int slotIndex, AvaloniaProperty property, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.OldValue is not double from || e.NewValue is not double to || double.IsNaN(from) || double.IsNaN(to) || from == to)
        {
            return;
        }

        Move(control, slotIndex, property, GetDuration(control), GetEaseOut(control), progress => from + ((to - from) * progress));
    }

    private static void MoveTransform(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        if (ToOperations(e.OldValue) is not TransformOperations from || ToOperations(e.NewValue) is not TransformOperations to)
        {
            return;
        }

        Move(control, RenderTransformSlot, Visual.RenderTransformProperty, GetDuration(control), GetEaseOut(control),
            progress => TransformOperations.Interpolate(from, to, progress));
    }

    private static TransformOperations? ToOperations(object? value)
    {
        return value switch
        {
            null => TransformOperations.Identity,
            TransformOperations operations => operations,
            _ => null
        };
    }

    private static void OnFadeInDurationChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        control.AttachedToVisualTree -= OnFadeInAttached;

        if (e.GetNewValue<TimeSpan>() > TimeSpan.Zero)
        {
            control.AttachedToVisualTree += OnFadeInAttached;

            if (control.IsAttachedToVisualTree())
            {
                FadeIn(control);
            }
        }
    }

    private static void OnFadeInAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control control)
        {
            FadeIn(control);
        }
    }

    private static void FadeIn(Control control)
    {
        Move(control, FadeInSlot, Visual.OpacityProperty, GetFadeInDuration(control), true, progress => progress);
    }

    private static void Move(Control control, int slotIndex, AvaloniaProperty property, TimeSpan duration, bool easeOut,
        Func<double, object> valueAt)
    {
        Slots slots = control.GetValue(SlotsProperty) ?? new Slots();
        control.SetValue(SlotsProperty, slots);
        Slot slot = slots[slotIndex];
        slot.Stop();

        ValueSource source = new();
        slot.Binding = control.Bind(property, source, BindingPriority.Animation);
        slot.Tween = FrameTween.Start(control, duration, easeOut, progress => source.Push(valueAt(progress)), () =>
        {
            // Releasing the value hands the property back to the style, or the code, that set the end value.
            IDisposable? binding = slot.Binding;
            slot.Binding = null;
            binding?.Dispose();
        });
    }

    private sealed class Slots
    {
        private readonly Slot[] _slots = [new(), new(), new(), new(), new()];

        public Slot this[int index] => _slots[index];
    }

    private sealed class Slot
    {
        public FrameTween? Tween;
        public IDisposable? Binding;

        public void Stop()
        {
            Tween?.Cancel();
            Tween = null;
            IDisposable? binding = Binding;
            Binding = null;
            binding?.Dispose();
        }
    }

    /// <summary>The values a move gives a property, pushed one for every frame.</summary>
    private sealed class ValueSource : IObservable<object?>
    {
        private IObserver<object?>? _observer;

        public IDisposable Subscribe(IObserver<object?> observer)
        {
            _observer = observer;
            return new Subscription(this);
        }

        public void Push(object value) => _observer?.OnNext(value);

        private sealed class Subscription(ValueSource owner) : IDisposable
        {
            public void Dispose() => owner._observer = null;
        }
    }
}
