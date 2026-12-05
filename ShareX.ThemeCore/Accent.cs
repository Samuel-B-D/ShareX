namespace ShareX.Themes;

/// <summary>
/// The theme DLL's own arithmetic for what it derives from the app's accent color: ShareX only tells it the accent and
/// whether the dark variant is in use (the DLL's ShareXThemeAccent export, called on the UI thread when either changes), and
/// the theme sets what it computes in the cells its bindings follow (ThemeHost.CellSet). Native code, no runtime: numbers
/// and the host's function pointers only. The theme compiler writes the data it reads: entries of a kind byte (0 a color,
/// 1 box shadows), the cell (an int), then the steps (a count, then each step's kind byte and its amount, a double); box
/// shadows have the light steps, the dark steps, the blur and the spread (doubles). A step is applied in order to the
/// color: <c>w</c> mixes it toward white by the amount, <c>k</c> toward black (alpha included), <c>a</c> sets its alpha to
/// the amount (0 to 1), <c>m</c> multiplies its alpha by the amount (0 to 255) over 255.
/// </summary>
public static unsafe class AccentCells
{
    public static void Update(ThemeHost* h, byte* data, int length, uint accent, int dark, int colorCtor)
    {
        var at = 0;
        while (at < length)
        {
            var kind = data[at++];
            var cell = ReadInt(data, ref at);
            if (kind == 0)
            {
                var color = Blend(data, ref at, accent);
                h->CellSet(cell, 0, Color(h, color, colorCtor));
            }
            else
            {
                var light = Blend(data, ref at, accent);
                var darkColor = Blend(data, ref at, accent);
                var blur = ReadDouble(data, ref at);
                var spread = ReadDouble(data, ref at);
                h->CellSet(cell, 1, h->BoxShadow(0.0, 0.0, blur, spread, dark != 0 ? darkColor : light, 0));
            }
        }
    }

    private static nint Color(ThemeHost* h, uint argb, int colorCtor) =>
        h->Ctor(colorCtor, (double)(argb >> 24), (double)((argb >> 16) & 255), (double)((argb >> 8) & 255), (double)(argb & 255), 0.0, 0.0);

    // The accent after the steps that follow in the data, as 0xAARRGGBB.
    private static uint Blend(byte* data, ref int at, uint accent)
    {
        int a = (int)(accent >> 24), r = (int)((accent >> 16) & 255), g = (int)((accent >> 8) & 255), b = (int)(accent & 255);
        int count = data[at++];
        for (var i = 0; i < count; ++i)
        {
            var kind = data[at++];
            var amount = ReadDouble(data, ref at);
            if (kind == 'w')
            {
                a = Mix(a, 255, amount);
                r = Mix(r, 255, amount);
                g = Mix(g, 255, amount);
                b = Mix(b, 255, amount);
            }
            else if (kind == 'k')
            {
                a = Mix(a, 255, amount);
                r = Mix(r, 0, amount);
                g = Mix(g, 0, amount);
                b = Mix(b, 0, amount);
            }
            else if (kind == 'a')
            {
                a = Round(255.0 * amount);
            }
            else if (kind == 'm')
            {
                // The alpha times the amount over 255, truncated: x / 255 as (x + 1 + (x >> 8)) >> 8, exact for the products
                // here, because the core library has no division (the AOT compiler's helpers for it are .NET's).
                var product = a * (int)amount;
                a = (product + 1 + (product >> 8)) >> 8;
            }
        }

        return ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
    }

    // From toward to by t (0 from, 1 to).
    private static int Mix(int from, int to, double t) => Round(from + ((to - from) * t));

    // Round half to even, for the values 0 to 255.
    private static int Round(double value)
    {
        var whole = (int)value;
        var fraction = value - whole;
        if (fraction > 0.5 || (fraction == 0.5 && (whole & 1) == 1))
        {
            ++whole;
        }

        return whole;
    }

    private static int ReadInt(byte* data, ref int at)
    {
        var value = *(int*)(data + at);
        at += 4;
        return value;
    }

    private static double ReadDouble(byte* data, ref int at)
    {
        var value = *(double*)(data + at);
        at += 8;
        return value;
    }
}
