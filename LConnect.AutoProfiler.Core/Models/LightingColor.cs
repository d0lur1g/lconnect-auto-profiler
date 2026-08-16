
namespace LConnect.AutoProfiler.Core.Models;

public sealed class LightingColor
{
    public object? ColorContext { get; set; } = null;
    public int A { get; set; } = 255;
    public int R { get; set; }
    public int G { get; set; }
    public int B { get; set; }
    public double ScA { get; set; } = 1.0;
    public double ScR { get; set; }
    public double ScG { get; set; }
    public double ScB { get; set; }

    /// <summary>
    /// Construit une couleur avec ses composantes linéaires Sc*, telles que L-Connect
    /// les calcule.
    /// </summary>
    public static LightingColor From(int a, int r, int g, int b) => new()
    {
        A   = a,
        R   = r,
        G   = g,
        B   = b,
        ScA = 1.0,
        ScR = ToLinear(r),
        ScG = ToLinear(g),
        ScB = ToLinear(b)
    };

    /// <summary>
    /// Conversion sRGB → linéaire, fonction de transfert IEC 61966-2-1 par morceaux.
    ///
    /// <para>
    /// Ce sont bien les Sc* que le matériel suit, pas les R/G/B : une formule approchée
    /// se voit à l'œil. Un gamma 2.2 pur, longtemps utilisé ici, s'écarte jusqu'à 0,008 —
    /// imperceptible dans les hautes lumières, mais il transforme un vert sombre
    /// RGB(11,61,11) en RGB(3,58,3). Vérifié contre les Sc* que L-Connect écrit lui-même
    /// dans ses exports : l'écart tombe alors à 4×10⁻⁸, soit la précision d'écriture.
    /// </para>
    /// </summary>
    public static double ToLinear(int c)
    {
        var v = c / 255.0;
        return v <= 0.04045
            ? v / 12.92
            : Math.Pow((v + 0.055) / 1.055, 2.4);
    }
}
