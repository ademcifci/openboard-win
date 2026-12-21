namespace OpenBoard.Shell;

/// <summary>WCAG 2.x contrast maths. Colours are opaque sRGB: alpha is NOT handled, composite translucent colours first.</summary>
public static class Contrast
{
    public static double Luminance(byte r, byte g, byte b)
    {
        static double Linear(byte v) { var c = v / 255.0; return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    }

    /// <summary>Contrast ratio 1..21, symmetric in its two colours.</summary>
    public static double Ratio(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2)
    {
        var a = Luminance(r1, g1, b1);
        var b = Luminance(r2, g2, b2);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    /// <summary>Ratio of two 0xAARRGGBB colours; the alpha byte is ignored.</summary>
    public static double Ratio(uint argb1, uint argb2) => Ratio(
        (byte)(argb1 >> 16), (byte)(argb1 >> 8), (byte)argb1,
        (byte)(argb2 >> 16), (byte)(argb2 >> 8), (byte)argb2);

    /// <summary>Fraction of a project's first color mixed into the window shell at 100% intensity.</summary>
    public const double WindowTintFactor = 0.20;

    /// <summary>Opaque 0xFFRRGGBB mix of a toward b by t (0..1).</summary>
    public static uint Blend(uint a, uint b, double t)
    {
        uint Ch(int shift) { int x = (int)(a >> shift) & 255, y = (int)(b >> shift) & 255; return (uint)(byte)(x + (y - x) * t); }
        return 0xFF000000u | Ch(16) << 16 | Ch(8) << 8 | Ch(0);
    }

    /// <summary>First candidate (in preference order) meeting <paramref name="minRatio"/> on every surface, else the one with the best worst-case ratio.</summary>
    public static uint PickFocusRing(IReadOnlyList<uint> candidates, IReadOnlyList<uint> surfaces, double minRatio = 3.0)
    {
        double Worst(uint c) => surfaces.Count == 0 ? double.MaxValue : surfaces.Min(s => Ratio(c, s));
        foreach (var c in candidates)
            if (Worst(c) >= minRatio) return c;
        return candidates.MaxBy(Worst);
    }
}
