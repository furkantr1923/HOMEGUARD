using System.Globalization;

namespace HomeGuard.Core;

public static class Colors
{
    public static (int R, int G, int B) Parse(string hex) { hex = hex.TrimStart('#'); var n = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture); return ((n >> 16) & 255, (n >> 8) & 255, n & 255); }
    public static string Hex(double r, double g, double b) => $"#{Byte(r):X2}{Byte(g):X2}{Byte(b):X2}";
    private static int Byte(double v) => (int)Math.Clamp(Math.Round(v), 0, 255);
    /// <summary>Lambalar rengi kendi aralığına yuvarlar; renk özünün (ton/doygunluk) yakınlığına bakılır.</summary>
    public static bool Near(string a, string b, double tolerance = .09)
    {
        var x = ToXy(a); var y = ToXy(b);
        return Math.Abs(x.X - y.X) < tolerance && Math.Abs(x.Y - y.Y) < tolerance;
    }
    public static (double X, double Y) ToXy(string hex)
    {
        var (r, g, b) = Parse(hex);
        static double G(int v) { var c = v / 255.0; return c > .04045 ? Math.Pow((c + .055) / 1.055, 2.4) : c / 12.92; }
        double R = G(r), Gr = G(g), B = G(b), X = R * .4124 + Gr * .3576 + B * .1805, Y = R * .2126 + Gr * .7152 + B * .0722, Z = R * .0193 + Gr * .1192 + B * .9505, sum = X + Y + Z;
        return sum <= 0 ? (.3127, .3290) : (Math.Round(X / sum, 4), Math.Round(Y / sum, 4));
    }
    public static string FromXy(double x, double y)
    {
        if (y <= 0) return "#FFFFFF";
        double X = x / y, Z = (1 - x - y) / y, r = X * 3.2406 - 1.5372 - Z * .4986, g = -X * .9689 + 1.8758 + Z * .0415, b = X * .0557 - .2040 + Z * 1.0570, max = Math.Max(r, Math.Max(g, b));
        static double C(double c) { c = Math.Max(0, c); return (c <= .0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - .055) * 255; }
        return max <= 0 ? "#FFFFFF" : Hex(C(r / max), C(g / max), C(b / max));
    }
}
