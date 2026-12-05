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
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Converters;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Controls.Primitives.Converters;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Transformation;
using Avalonia.Styling;
using ShareX.AvaloniaUI.Controls;
using ShareX.Icons;
using ShareX.AvaloniaUI.Motion;
using ShareX.AvaloniaUI.Theming;
using Path = Avalonia.Controls.Shapes.Path;
using XamlDataTemplate = Avalonia.Markup.Xaml.Templates.DataTemplate;

// What ShareX declares, on purpose, that a theme can use beyond what the code and views of its assemblies already name. The theme
// surface (ShareX.Roslyn/ThemeSurface) is what ShareX uses and nothing else: the types the C# of ShareX.Avalonia and the compiled
// views' XAML of every ShareX assembly name, their bases and template parts, their Avalonia properties; these are what that
// cannot see, because the code that needs them is Avalonia's own, inside the controls ShareX uses, or the XAML compiler's. A type
// listed has all its members in the surface (the CLR ones too), and can be made. A theme that needs more fails its build
// (SXTHEME01): adding a type here is a decision about ShareX, never a theme's.
[assembly: ThemeContract(
    // What a style, a control theme or a template is made of: XAML's own, whatever the theme.
    typeof(Style), typeof(StyleBase), typeof(Setter), typeof(ControlTheme), typeof(TemplateBinding), typeof(MultiBinding), typeof(XamlDataTemplate),
    typeof(Styles), typeof(StyledElement), typeof(InputElement),
    typeof(Transitions), typeof(DoubleTransition), typeof(CubicEaseOut), typeof(AvaloniaList<double>),
    typeof(BrushTransition), typeof(TransformOperations),

    // What a theme draws with: drawings, geometries, brushes, transforms and shapes.
    typeof(DrawingImage), typeof(DrawingGroup), typeof(DrawingCollection), typeof(GeometryDrawing), typeof(RectangleGeometry),
    typeof(SolidColorBrush), typeof(LinearGradientBrush), typeof(RadialGradientBrush), typeof(GradientStop), typeof(Brushes),
    typeof(MatrixTransform), typeof(RotateTransform), typeof(Path), typeof(Rectangle), typeof(Ellipse), typeof(TextDecorations),

    // The presenters, containers and parts of the controls ShareX uses (their logic looks for them in the template).
    typeof(ScrollContentPresenter), typeof(ItemsPresenter), typeof(AccessText), typeof(AdornerLayer), typeof(PopupRoot),
    typeof(TreeViewItem), typeof(ButtonSpinner), typeof(FlyoutPresenter), typeof(MenuFlyoutPresenter), typeof(DataValidationErrors),
    typeof(UniformGrid), typeof(Canvas), typeof(LayoutTransformControl), typeof(RowDefinition), typeof(ScrollGestureRecognizer),
    typeof(KeyboardNavigation), typeof(Cursor),
    typeof(ToggleButton), typeof(Thumb), typeof(RepeatButton),
    typeof(WindowTransparencyLevel),
    typeof(WindowDrawnDecorations), typeof(WindowDrawnDecorationsContent),
    typeof(TextBox), typeof(ScrollBar), typeof(ScrollViewer), typeof(HeaderedContentControl), typeof(TextElement), typeof(Inline),
    typeof(MenuScrollingVisibilityConverter), typeof(TreeViewItemIndentConverter), typeof(PlatformKeyGestureConverter),

    // The controls ShareX's other assemblies make in code (menus, tab pages, expanders, the color picker windows' parts: their C# is not
    // walked) and what their templates are made of.
    typeof(Menu), typeof(SplitButton), typeof(TextTrimming), typeof(ToolTipTextConverter), typeof(TabControl), typeof(TabItem), typeof(Expander), typeof(DropDownButton), typeof(PathIcon), typeof(TickBar),
    typeof(ColorPreviewer), typeof(ColorSlider), typeof(ColorSpectrum), typeof(FluentColorPalette), typeof(OverlayPopupHost), typeof(Flyout),
    typeof(CompiledBinding), typeof(ImmutableSolidColorBrush), typeof(DrawingBrush), typeof(VisualBrush), typeof(TileBrush),
    typeof(PathGeometry), typeof(PathFigure), typeof(PathFigures), typeof(PathSegment), typeof(PathSegments), typeof(BezierSegment),
    typeof(LineSegment), typeof(GeometryGroup), typeof(GeometryCollection), typeof(RelativeRect),
    typeof(ColorToDisplayNameConverter), typeof(CornerRadiusFilterConverter), typeof(CornerRadiusToDoubleConverter), typeof(DoNothingForNullConverter),
    typeof(EnumToBoolConverter), typeof(MarginMultiplierConverter), typeof(StringFormatConverter), typeof(ToBrushConverter),
    typeof(AccentColorConverter), typeof(ContrastBrushConverter), typeof(BoolConverters), typeof(ObjectConverters), typeof(StringConverters),
    typeof(System.Globalization.NumberFormatInfo),
    typeof(ColorComponent), typeof(Corners), typeof(TickBarPlacement), typeof(TileMode), typeof(FrameTransitionTargets),

    // ShareX's own controls the theme templates use.
    typeof(IconPresenter), typeof(FrameIndeterminateBar), typeof(IconView))]

namespace ShareX.AvaloniaUI.Theming
{
    /// <summary>The types ShareX declares a theme can use (ThemeContract.cs says why).</summary>
    [AttributeUsage(AttributeTargets.Assembly)]
    internal sealed class ThemeContractAttribute(params Type[] types) : Attribute
    {
        public Type[] Types { get; } = types;
    }
}
