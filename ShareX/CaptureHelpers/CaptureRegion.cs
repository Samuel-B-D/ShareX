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

using ShareX.HelpersLib;
using ShareX.ScreenCaptureLib;
using ShareX.ScreenCaptureLib.Presentation.RegionCapture;
using SkiaSharp;
using System;
using System.Drawing;
using System.Threading.Tasks;
using Bitmap = SkiaSharp.SKBitmap;

namespace ShareX
{
    public class CaptureRegion : CaptureBase
    {
        // Lets the region capture window disappear and the window's title bar finish fading to its active color, which
        // Windows starts when the region capture window closes. Shorter waits failed on Windows 11 because the two white
        // background captures differed.
        private const int TransparentCaptureDelay = 300;

        // This capture's RegionCaptureIntegration.BeginCaptureInput: ending it never ends a newer capture.
        private int captureInput;

        protected override TaskMetadata Execute(TaskSettings taskSettings)
        {
            return null;
        }

        protected override void OnCaptureStarting()
        {
            // From the first moment of the capture flow, Escape cancels it whenever it is pressed, and no other capture
            // starts until it ends (ExecuteAsync or OnCaptureAborted).
            captureInput = RegionCaptureIntegration.BeginCaptureInput();
        }

        protected override void OnCaptureAborted()
        {
            RegionCaptureIntegration.ConcealPrewarmedWindow();
            RegionCaptureIntegration.EndCaptureInput(captureInput);
        }

        protected sealed override async Task<TaskMetadata> ExecuteAsync(TaskSettings taskSettings)
        {
            try
            {
                return await ExecuteCaptureAsync(taskSettings);
            }
            finally
            {
                // Every path out of the capture goes through here.
                RegionCaptureIntegration.EndCaptureInput(captureInput);
            }
        }

        protected virtual Task<TaskMetadata> ExecuteCaptureAsync(TaskSettings taskSettings)
        {
            return ExecuteRegionCaptureAvaloniaAsync(taskSettings);
        }

        protected async Task<TaskMetadata> ExecuteRegionCaptureAvaloniaAsync(TaskSettings taskSettings)
        {
            // Normally already started in OnCaptureStarting (keeps its state); ended by ExecuteAsync.
            captureInput = RegionCaptureIntegration.BeginCaptureInput();

            if (RegionCaptureIntegration.IsCancelRequested)
            {
                // Escape was pressed right after the hotkey: do not even take the screenshot.
                DebugHelper.WriteLine("Region capture: Escape pressed before the screenshot, capture dropped.");
                return null;
            }

            Screenshot screenshot = TaskHelpers.GetScreenshot(taskSettings);
            screenshot.CaptureCursor = false;

            // Without a screenshot delay this runs right after the hotkey: the desktop as it was when its modifier was
            // pressed (before Alt closed menus and popups) is the screenshot.
            // (Not when desktop icons are hidden for the capture: the frame still shows them.)
            screenshot.UseHotkeyFrame = taskSettings.CaptureSettings.ScreenshotDelay <= 0 &&
                !taskSettings.CaptureSettings.CaptureAutoHideDesktopIcons;

            bool activeMonitorMode = taskSettings.CaptureSettings.RegionCaptureOptions.ActiveMonitorMode;
            Rectangle screenBounds = activeMonitorMode
                ? CaptureHelpers.GetActiveScreenBounds()
                : CaptureHelpers.GetScreenBounds();

            // Nothing is shown before the screenshot is taken: a window appearing over other applications (even one
            // excluded from capture) changes the window under the mouse, and their popups, menus, tooltips and hover
            // previews close before the frame is composed. The overlay is then shown in one step, screenshot included
            // (RegionCaptureIntegration.CaptureAsync attaches it in this hotkey message): showing it in parts lets the
            // live desktop, which no longer matches the screenshot, flash for a frame.

            // The capture is a new bitmap owned by the request, no extra copy needed.
            SKBitmap frozenScreenshot = null;
            SKBitmap cursorBitmap = null;
            Point cursorPosition = Point.Empty;

            try
            {
                frozenScreenshot = activeMonitorMode
                    ? screenshot.CaptureActiveMonitor()
                    : screenshot.CaptureFullscreen();

                long hotkeyTimestamp = RegionCaptureKeyboardGuard.HotkeyTimestamp;

                if (hotkeyTimestamp != 0)
                {
                    DebugHelper.WriteLine($"Region capture: screenshot ready {System.Diagnostics.Stopwatch.GetElapsedTime(hotkeyTimestamp).TotalMilliseconds:0.0} ms after the hotkey key press.");
                }
                else
                {
                    DebugHelper.WriteLine("Region capture: screenshot ready (the hotkey key press was not seen by the keyboard guard).");
                }

                if (frozenScreenshot == null || RegionCaptureIntegration.IsCancelRequested)
                {
                    // No screenshot, or Escape was pressed while it was taken.
                    DebugHelper.WriteLine(frozenScreenshot == null ? "Region capture: no screenshot." : "Region capture: Escape pressed while the screenshot was taken, capture dropped.");
                    frozenScreenshot?.Dispose();
                    RegionCaptureIntegration.ConcealPrewarmedWindow();
                    return null;
                }

                if (taskSettings.CaptureSettings.ShowCursor)
                {
                    CursorData cursorData = new CursorData();
                    if (cursorData.IsVisible)
                    {
                        cursorBitmap = cursorData.ToBitmap(frozenScreenshot, screenBounds.Location);
                        cursorPosition = new Point(
                            cursorData.DrawPosition.X - screenBounds.X,
                            cursorData.DrawPosition.Y - screenBounds.Y);
                    }
                }
            }
            catch
            {
                RegionCaptureIntegration.ConcealPrewarmedWindow();
                frozenScreenshot?.Dispose();
                cursorBitmap?.Dispose();
                throw;
            }

            AvaloniaRegionCaptureRequest request = new AvaloniaRegionCaptureRequest
            {
                Screenshot = frozenScreenshot,
                // Screen captures are opaque: WindowsImageInterop.Capture and HDR correction set alpha to 255.
                ScreenshotIsOpaque = true,
                ScreenBounds = screenBounds,
                RegionCaptureOptions = taskSettings.CaptureSettingsReference.RegionCaptureOptions,
                ImageEditorOptions = taskSettings.ToolsSettingsReference.ImageEditorOptions,
                EnableAnnotations = !taskSettings.AdvancedSettings.RegionCaptureDisableAnnotation,
                AllowMultipleRegions = true,
                CursorBitmap = cursorBitmap,
                CursorPosition = cursorPosition
            };

            AvaloniaRegionCaptureResult result = await RegionCaptureIntegration.CaptureAsync(request);
            if (result == null)
            {
                return null;
            }

            using (result.Image)
            {
                Bitmap output = null;

                if (result.WindowHandle != IntPtr.Zero && taskSettings.CaptureSettings.CaptureTransparent)
                {
                    output = await CaptureWindowTransparentAsync(taskSettings, result);
                }

                output ??= result.Image.Copy();
                TaskMetadata metadata = new TaskMetadata(output);

                if (result.ImageModified)
                {
                    AllowAnnotation = false;
                }

                if (result.WindowInfo != null)
                {
                    metadata.UpdateInfo(result.WindowInfo);
                }

                return metadata;
            }
        }

        /// <summary>
        /// When a detected window was captured whole, gives it the rounded corners and, with "Capture window with
        /// shadow", the shadow that window capture has with "Capture window with transparency". The pixels inside the
        /// window, annotations included, still come from the region capture. Returns null if that isn't possible.
        /// </summary>
        private static async Task<Bitmap> CaptureWindowTransparentAsync(TaskSettings taskSettings, AvaloniaRegionCaptureResult result)
        {
            await Task.Delay(TransparentCaptureDelay);

            try
            {
                Screenshot screenshot = TaskHelpers.GetScreenshot(taskSettings);
                screenshot.CaptureCursor = false;
                return screenshot.CaptureWindowTransparent(result.WindowHandle, result.Image, result.ScreenRectangle);
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e, "Transparent window capture failed.");
                return null;
            }
        }
    }
}
