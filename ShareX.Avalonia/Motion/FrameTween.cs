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

namespace ShareX.AvaloniaUI.Motion;

/// <summary>
/// A value moving from 0 to 1 over a duration, one step for every frame the window draws
/// (<see cref="TopLevel.RequestAnimationFrame"/>). Avalonia's animation system (Animation, key frames, animators,
/// easings, transitions, page transitions) costs about 1 MB of the NativeAOT executable, so ShareX draws its few
/// animations this way instead and keeps that system out of the binary.
/// </summary>
public sealed class FrameTween
{
    private readonly TopLevel _topLevel;
    private readonly TimeSpan _duration;
    private readonly bool _easeOut;
    private readonly Action<double> _apply;
    private readonly Action? _completed;
    private readonly Action<TimeSpan> _onFrame;
    private TimeSpan? _origin;
    private bool _finished;

    private FrameTween(TopLevel topLevel, TimeSpan duration, bool easeOut, Action<double> apply, Action? completed)
    {
        _topLevel = topLevel;
        _duration = duration;
        _easeOut = easeOut;
        _apply = apply;
        _completed = completed;
        _onFrame = OnFrame;
    }

    /// <summary>True once the tween reached its end or was cancelled.</summary>
    public bool IsFinished => _finished;

    /// <summary>Cubic ease out, the curve of every ShareX animation that is not linear.</summary>
    public static double EaseOutCubic(double progress)
    {
        double inverse = 1 - progress;
        return 1 - (inverse * inverse * inverse);
    }

    /// <summary>
    /// Starts a tween on the window showing <paramref name="target"/>: <paramref name="apply"/> gets the (eased)
    /// progress, 0 at once and 1 on the last frame, then <paramref name="completed"/> runs. A target outside a window
    /// jumps to the end at once.
    /// </summary>
    public static FrameTween Start(Visual target, TimeSpan duration, bool easeOut, Action<double> apply, Action? completed = null)
    {
        if (TopLevel.GetTopLevel(target) is not TopLevel topLevel || duration <= TimeSpan.Zero)
        {
            apply(1);
            completed?.Invoke();
            return new FrameTween(null!, duration, easeOut, apply, completed) { _finished = true };
        }

        FrameTween tween = new(topLevel, duration, easeOut, apply, completed);
        apply(0);
        topLevel.RequestAnimationFrame(tween._onFrame);
        return tween;
    }

    /// <summary>Stops the tween where it is, without a last step and without <c>completed</c>.</summary>
    public void Cancel()
    {
        _finished = true;
    }

    private void OnFrame(TimeSpan time)
    {
        if (_finished)
        {
            return;
        }

        _origin ??= time;
        double progress = Math.Clamp((time - _origin.Value) / _duration, 0, 1);
        _apply(_easeOut ? EaseOutCubic(progress) : progress);

        if (progress < 1)
        {
            _topLevel.RequestAnimationFrame(_onFrame);
            return;
        }

        _finished = true;
        _completed?.Invoke();
    }
}
