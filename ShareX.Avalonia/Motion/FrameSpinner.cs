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
using Avalonia.Media;
using Avalonia.VisualTree;

namespace ShareX.AvaloniaUI.Motion;

/// <summary>
/// Turns a control once a second (a loading icon), drawn frame by frame (<see cref="TopLevel.RequestAnimationFrame"/>) only
/// while the control and its parents are visible: a hidden spinner costs no frame. Set the transform origin (50%,50%) in the
/// style; the control's RenderTransform is the spinner's rotation.
/// </summary>
public sealed class FrameSpinner
{
    private const double SecondsPerTurn = 1;

    public static readonly AttachedProperty<bool> IsSpinningProperty =
        AvaloniaProperty.RegisterAttached<FrameSpinner, Control, bool>("IsSpinning");

    private static readonly AttachedProperty<Spin?> SpinProperty =
        AvaloniaProperty.RegisterAttached<FrameSpinner, Control, Spin?>("Spin");

    static FrameSpinner()
    {
        IsSpinningProperty.Changed.AddClassHandler<Control>(OnIsSpinningChanged);
    }

    private FrameSpinner()
    {
    }

    public static bool GetIsSpinning(Control control) => control.GetValue(IsSpinningProperty);
    public static void SetIsSpinning(Control control, bool value) => control.SetValue(IsSpinningProperty, value);

    private static void OnIsSpinningChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        Spin? spin = control.GetValue(SpinProperty);

        if (e.GetNewValue<bool>())
        {
            if (spin == null)
            {
                spin = new Spin(control);
                control.SetValue(SpinProperty, spin);
            }

            spin.Enable();
        }
        else
        {
            spin?.Disable();
        }
    }

    private sealed class Spin
    {
        private readonly Control _control;
        private readonly RotateTransform _rotation = new();
        private readonly Action<TimeSpan> _onFrame;
        private readonly EventHandler<AvaloniaPropertyChangedEventArgs> _onWatchedChanged;
        private readonly List<Visual> _watched = [];
        private bool _enabled;
        private bool _requested;
        private TimeSpan? _origin;

        public Spin(Control control)
        {
            _control = control;
            _onFrame = OnFrame;
            _onWatchedChanged = OnWatchedChanged;
        }

        public void Enable()
        {
            if (_enabled)
            {
                return;
            }

            _enabled = true;
            _control.RenderTransform = _rotation;
            _control.AttachedToVisualTree += OnAttached;
            _control.DetachedFromVisualTree += OnDetached;

            if (_control.IsAttachedToVisualTree())
            {
                Watch();
                Request();
            }
        }

        public void Disable()
        {
            if (!_enabled)
            {
                return;
            }

            _enabled = false;
            _control.AttachedToVisualTree -= OnAttached;
            _control.DetachedFromVisualTree -= OnDetached;
            Unwatch();
            _origin = null;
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
            if (_requested || !_enabled || !_control.IsEffectivelyVisible || TopLevel.GetTopLevel(_control) is not TopLevel topLevel)
            {
                return;
            }

            _requested = true;
            topLevel.RequestAnimationFrame(_onFrame);
        }

        private void OnFrame(TimeSpan time)
        {
            _requested = false;

            if (!_enabled || !_control.IsEffectivelyVisible)
            {
                _origin = null;
                return;
            }

            _origin ??= time;
            _rotation.Angle = (time - _origin.Value).TotalSeconds % SecondsPerTurn / SecondsPerTurn * 360;
            Request();
        }
    }
}
