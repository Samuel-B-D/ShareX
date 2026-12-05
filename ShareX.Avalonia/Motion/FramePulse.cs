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
using Avalonia.VisualTree;

namespace ShareX.AvaloniaUI.Motion;

/// <summary>The opacity pulses <see cref="FramePulse"/> plays.</summary>
public enum FramePulseMode
{
    None,

    /// <summary>1.2 s, opacity 0.4 to 1 and back, forever (a highlighted guide button).</summary>
    Breathe,

    /// <summary>0.6 s once, opacity 1, 0.2 at 35%, 1 at 70% (a status dot that just pinged).</summary>
    Ping
}

/// <summary>
/// Repeats a value over a period, one step for every frame the window draws (<see cref="TopLevel.RequestAnimationFrame"/>),
/// and only while the control is effectively visible: a hidden control costs no frame. Replaces key frame animations
/// (<c>Style.Animations</c>), which pull Avalonia's whole animation system into the NativeAOT executable.
/// </summary>
public sealed class FrameLoop
{
    private readonly Control _control;
    private readonly TimeSpan _period;
    private readonly bool _repeat;
    private readonly Action<double> _apply;
    private readonly Action? _stopped;
    private readonly Action<TimeSpan> _onFrame;
    private readonly EventHandler<AvaloniaPropertyChangedEventArgs> _onWatchedChanged;
    private readonly List<Visual> _watched = [];
    private bool _running;
    private bool _requested;
    private TimeSpan? _origin;

    /// <param name="control">The control that shows the value; the loop runs while it is visible.</param>
    /// <param name="period">One cycle.</param>
    /// <param name="repeat">False plays one cycle then stops.</param>
    /// <param name="apply">Gets the progress inside the period, 0 to 1 (a repeating loop wraps, never reaches 1).</param>
    /// <param name="stopped">Runs when the loop ends or is stopped: releases what <paramref name="apply"/> set.</param>
    public FrameLoop(Control control, TimeSpan period, bool repeat, Action<double> apply, Action? stopped = null)
    {
        _control = control;
        _period = period;
        _repeat = repeat;
        _apply = apply;
        _stopped = stopped;
        _onFrame = OnFrame;
        _onWatchedChanged = OnWatchedChanged;
    }

    public void Start()
    {
        if (_running)
        {
            return;
        }

        _running = true;
        _origin = null;
        _control.AttachedToVisualTree += OnAttached;
        _control.DetachedFromVisualTree += OnDetached;

        if (_control.IsAttachedToVisualTree())
        {
            Watch();
            Request();
        }
    }

    public void Stop()
    {
        if (!_running)
        {
            return;
        }

        _running = false;
        _origin = null;
        _control.AttachedToVisualTree -= OnAttached;
        _control.DetachedFromVisualTree -= OnDetached;
        Unwatch();
        _stopped?.Invoke();
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        Watch();
        Request();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        Unwatch();
        _origin = null;
    }

    // The control shows when it and every parent do: any of them turning visible starts the frames again.
    private void Watch()
    {
        Unwatch();
        _watched.Add(_control);
        _watched.AddRange(_control.GetVisualAncestors());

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
        if (e.Property == Visual.IsVisibleProperty)
        {
            Request();
        }
    }

    private void Request()
    {
        if (_requested || !_running || !_control.IsEffectivelyVisible || TopLevel.GetTopLevel(_control) is not TopLevel topLevel)
        {
            return;
        }

        _requested = true;
        topLevel.RequestAnimationFrame(_onFrame);
    }

    private void OnFrame(TimeSpan time)
    {
        _requested = false;

        if (!_running)
        {
            return;
        }

        if (!_control.IsEffectivelyVisible)
        {
            _origin = null;
            return;
        }

        _origin ??= time;
        double progress = (time - _origin.Value) / _period;

        if (!_repeat && progress >= 1)
        {
            Stop();
            return;
        }

        _apply(_repeat ? progress - Math.Floor(progress) : progress);
        Request();
    }
}

/// <summary>
/// The opacity pulses of <c>Style.Animations</c> as an attached property: a style sets <see cref="ModeProperty"/> (for
/// example on a class), the control's Opacity follows the pulse while it is set and returns to its style value after.
/// </summary>
public sealed class FramePulse
{
    public static readonly AttachedProperty<FramePulseMode> ModeProperty =
        AvaloniaProperty.RegisterAttached<FramePulse, Control, FramePulseMode>("Mode");

    private static readonly AttachedProperty<Pulse?> PulseProperty =
        AvaloniaProperty.RegisterAttached<FramePulse, Control, Pulse?>("Pulse");

    static FramePulse()
    {
        ModeProperty.Changed.AddClassHandler<Control>(OnModeChanged);
    }

    private FramePulse()
    {
    }

    public static FramePulseMode GetMode(Control control) => control.GetValue(ModeProperty);
    public static void SetMode(Control control, FramePulseMode value) => control.SetValue(ModeProperty, value);

    private static void OnModeChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        control.GetValue(PulseProperty)?.Stop();
        control.SetValue(PulseProperty, null);

        FramePulseMode mode = e.GetNewValue<FramePulseMode>();

        if (mode != FramePulseMode.None)
        {
            Pulse pulse = new(control, mode);
            control.SetValue(PulseProperty, pulse);
            pulse.Start();
        }
    }

    private sealed class Pulse : IObservable<object?>
    {
        private readonly Control _control;
        private readonly FrameLoop _loop;
        private readonly FramePulseMode _mode;
        private IObserver<object?>? _observer;
        private IDisposable? _binding;

        public Pulse(Control control, FramePulseMode mode)
        {
            _control = control;
            _mode = mode;
            _loop = new FrameLoop(control, TimeSpan.FromSeconds(mode == FramePulseMode.Breathe ? 1.2 : 0.6),
                mode == FramePulseMode.Breathe, Apply, Release);
        }

        public void Start()
        {
            _binding = _control.Bind(Visual.OpacityProperty, this, BindingPriority.Animation);
            _loop.Start();
        }

        public void Stop() => _loop.Stop();

        public IDisposable Subscribe(IObserver<object?> observer)
        {
            _observer = observer;
            return new Subscription(this);
        }

        private void Apply(double progress)
        {
            double opacity = _mode == FramePulseMode.Breathe
                ? 0.4 + (0.6 * (1 - Math.Abs((progress * 2) - 1)))
                : progress < 0.35 ? 1 - (0.8 * (progress / 0.35))
                : progress < 0.7 ? 0.2 + (0.8 * ((progress - 0.35) / 0.35))
                : 1;

            _observer?.OnNext(opacity);
        }

        // Releasing the binding hands Opacity back to the style.
        private void Release()
        {
            IDisposable? binding = _binding;
            _binding = null;
            binding?.Dispose();
        }

        private sealed class Subscription(Pulse owner) : IDisposable
        {
            public void Dispose() => owner._observer = null;
        }
    }
}
