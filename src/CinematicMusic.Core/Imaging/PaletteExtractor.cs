namespace CinematicMusic.Core.Imaging;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParse(string? hex, out Rgb rgb)
    {
        rgb = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 8) s = s[2..]; // ARGB → RGB
        if (s.Length != 6) return false;
        try
        {
            rgb = new Rgb(Convert.ToByte(s[..2], 16), Convert.ToByte(s[2..4], 16), Convert.ToByte(s[4..6], 16));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public (double H, double S, double V) ToHsv()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var d = max - min;
        double h = 0;
        if (d > 0)
        {
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
        }
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }

    public static Rgb FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return new Rgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}

/// <summary>
/// Extracts two vivid, glow-friendly accent colors from album artwork.
/// Works on raw 32-bit BGRA pixels so it has no UI-framework dependency.
/// </summary>
public static class PaletteExtractor
{
    public static (Rgb Primary, Rgb Secondary) Extract(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        if (width <= 0 || height <= 0) return Fallback;

        // Hue histogram (24 bins of 15°) weighted by saturation and brightness.
        const int bins = 24;
        var weight = new double[bins];
        var sumS = new double[bins];
        var sumV = new double[bins];
        var sumHx = new double[bins];
        var sumHy = new double[bins];
        double totalLuma = 0;
        int samples = 0;

        var step = Math.Max(1, Math.Min(width, height) / 64);
        for (var y = 0; y < height; y += step)
        {
            var row = y * stride;
            for (var x = 0; x < width; x += step)
            {
                var i = row + x * 4;
                if (i + 2 >= bgra.Length) break;
                var px = new Rgb(bgra[i + 2], bgra[i + 1], bgra[i]);
                var (h, s, v) = px.ToHsv();
                totalLuma += v;
                samples++;
                if (v < 0.12 || s < 0.18) continue; // ignore near-black and greys
                var w = s * s * (0.35 + v);
                var bin = (int)(h / (360.0 / bins)) % bins;
                weight[bin] += w;
                sumS[bin] += s * w;
                sumV[bin] += v * w;
                var rad = h * Math.PI / 180;
                sumHx[bin] += Math.Cos(rad) * w;
                sumHy[bin] += Math.Sin(rad) * w;
            }
        }

        if (samples == 0) return Fallback;

        // Smooth histogram with neighbours so near hues cluster.
        var smooth = new double[bins];
        for (var b = 0; b < bins; b++)
            smooth[b] = weight[b] + 0.5 * (weight[(b + bins - 1) % bins] + weight[(b + 1) % bins]);

        var first = ArgMax(smooth, -1, 0);
        if (first < 0 || weight[first] <= 1e-6)
        {
            // Monochrome artwork: use a cool neutral glow so it still looks intentional.
            return totalLuma / samples > 0.6
                ? (new Rgb(0xF2, 0xF2, 0xFF), new Rgb(0xB8, 0xC4, 0xFF))
                : Fallback;
        }

        var second = ArgMax(smooth, first, 3); // at least 45° away
        var primary = Neon(BinHue(first, sumHx, sumHy), sumS[first] / weight[first]);
        Rgb secondary;
        if (second >= 0 && smooth[second] > smooth[first] * 0.12 && weight[second] > 0)
        {
            secondary = Neon(BinHue(second, sumHx, sumHy), sumS[second] / weight[second]);
        }
        else
        {
            var (h, s, _) = primary.ToHsv();
            secondary = Neon(h + 40, s);
        }
        return (primary, secondary);
    }

    public static (Rgb Primary, Rgb Secondary) Fallback => (new Rgb(0xFF, 0x2D, 0xB4), new Rgb(0x8A, 0x3B, 0xFF));

    /// <summary>Pushes a color into a bright, saturated range so it reads as neon on black.</summary>
    public static Rgb Neon(double hue, double saturation)
    {
        var s = Math.Clamp(saturation * 1.15, 0.55, 0.95);
        return Rgb.FromHsv(hue, s, 1.0);
    }

    private static double BinHue(int bin, double[] hx, double[] hy)
    {
        var a = Math.Atan2(hy[bin], hx[bin]) * 180 / Math.PI;
        return a < 0 ? a + 360 : a;
    }

    private static int ArgMax(double[] values, int exclude, int minDistance)
    {
        var best = -1;
        double bestVal = 0;
        for (var i = 0; i < values.Length; i++)
        {
            if (exclude >= 0)
            {
                var dist = Math.Abs(i - exclude);
                dist = Math.Min(dist, values.Length - dist);
                if (dist < minDistance) continue;
            }
            if (values[i] > bestVal)
            {
                bestVal = values[i];
                best = i;
            }
        }
        return best;
    }
}
