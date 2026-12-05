namespace ShareX.Themes.Authoring;

using System;
using System.Globalization;

using Avalonia;
using Avalonia.Data;
using Avalonia.Media;

// What a theme's AXAML uses to write colors made from the app's accent color, compiled into each theme's IL assembly
// (Theme.targets): authoring only. The theme compiler reads the steps from the objects the XAML makes and writes them as data
// the theme DLL computes from, with its own arithmetic (ShareX.ThemeCore/Accent.cs: the steps' meaning); nothing here runs in
// the DLL or in ShareX, and the values these observables give (the compiler runs the XAML headless) are never used.

/// <summary>
/// <c>{t:Accent 'steps'}</c>: a color of the theme made from the accent color, kept up to date when the accent changes (a
/// binding). The steps apply in order to the accent: <c>w.3</c> mixes it 30% toward white, <c>k.3</c> toward black,
/// <c>a.8</c> sets its alpha to 80%; none is the accent itself. Declare it with <c>xmlns:t="using:ShareX.Themes.Authoring"</c>.
/// </summary>
public sealed class AccentExtension
{
    public AccentExtension()
    {
    }

    public AccentExtension(string steps)
    {
        this.Steps = steps;
    }

    public string Steps { get; set; } = string.Empty;

    public BindingBase ProvideValue(IServiceProvider serviceProvider) => new AccentColors(AccentBlend.Parse(this.Steps)).ToBinding();
}

/// <summary>
/// <c>{t:AccentShadow Light='steps' Dark='steps' Blur=n Spread=n}</c>: a glow (box shadow) of an accent-made color,
/// differing between the light and the dark variant, kept up to date when either changes.
/// </summary>
public sealed class AccentShadowExtension
{
    public string Light { get; set; } = string.Empty;

    public string Dark { get; set; } = string.Empty;

    public double Blur { get; set; }

    public double Spread { get; set; }

    public BindingBase ProvideValue(IServiceProvider serviceProvider) =>
        new AccentShadows(AccentBlend.Parse(this.Light), AccentBlend.Parse(this.Dark), this.Blur, this.Spread).ToBinding();
}

/// <summary>The steps that make a color from the accent (w, k, a as above; m multiplies the alpha by the amount over 255).</summary>
public readonly struct AccentBlend(AccentBlend.Step[] steps)
{
    public Step[] Steps { get; } = steps;

    public static AccentBlend Parse(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var steps = new Step[parts.Length];
        for (var i = 0; i < parts.Length; ++i)
        {
            steps[i] = new Step(parts[i][0], double.Parse(parts[i].AsSpan(1), NumberStyles.Float, CultureInfo.InvariantCulture));
        }

        return new AccentBlend(steps);
    }

    /// <summary>The same steps and one more.</summary>
    public AccentBlend With(char kind, double amount)
    {
        var made = new Step[this.Steps.Length + 1];
        this.Steps.CopyTo(made, 0);
        made[^1] = new Step(kind, amount);
        return new AccentBlend(made);
    }

    public readonly record struct Step(char Kind, double Amount);
}

/// <summary>An accent-made color as an observable (the binding's source).</summary>
public sealed class AccentColors(AccentBlend blend) : IObservable<Color>
{
    public AccentBlend Blend { get; } = blend;

    public IDisposable Subscribe(IObserver<Color> observer)
    {
        observer.OnNext(default);
        return new Nothing();
    }
}

/// <summary>An accent-made glow as an observable.</summary>
public sealed class AccentShadows(AccentBlend light, AccentBlend dark, double blur, double spread) : IObservable<BoxShadows>
{
    public AccentBlend Light { get; } = light;

    public AccentBlend Dark { get; } = dark;

    public double Blur { get; } = blur;

    public double Spread { get; } = spread;

    public IDisposable Subscribe(IObserver<BoxShadows> observer)
    {
        observer.OnNext(default);
        return new Nothing();
    }
}

internal sealed class Nothing : IDisposable
{
    public void Dispose()
    {
    }
}
