using LConnect.AutoProfiler.Core.Models;
using Xunit;

namespace LConnect.AutoProfiler.Tests;

/// <summary>
/// Les valeurs attendues sont relevées dans les exports produits par L-Connect
/// lui-même : c'est la référence, pas une formule supposée.
///
/// <para>
/// Attention à la provenance : les réglages persistés dans le device store peuvent
/// avoir été écrits d'après des Sc* erronés, auquel cas leurs R/G/B ont dérivé. Seuls
/// les exports font foi.
/// </para>
/// </summary>
public class LightingColorTests
{
    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(2, 0.000607054)]        // sous le seuil : segment linéaire
    [InlineData(3, 0.000910581)]
    [InlineData(11, 0.003346536)]
    [InlineData(20, 0.006995411)]
    [InlineData(57, 0.040915199)]
    [InlineData(215, 0.679542482)]
    [InlineData(238, 0.854992628)]
    [InlineData(255, 1.0)]
    public void ToLinear_reproduit_les_valeurs_de_L_Connect(int channel, double expected)
    {
        Assert.Equal(expected, LightingColor.ToLinear(channel), precision: 7);
    }

    /// <summary>
    /// Le gamma 2.2 pur, longtemps utilisé ici, colle dans les hautes lumières et
    /// dérape dans les basses — là où le matériel le montre le plus.
    /// </summary>
    [Fact]
    public void Un_gamma_2_2_pur_serait_faux_dans_les_basses_lumieres()
    {
        var gamma22 = Math.Pow(11 / 255.0, 2.2);

        Assert.Equal(0.003346536, LightingColor.ToLinear(11), precision: 7);
        Assert.True(Math.Abs(gamma22 - 0.003346536) > 0.002,
            "le gamma 2.2 doit s'écarter nettement, sinon ce test ne protège rien");
    }

    [Fact]
    public void From_remplit_les_composantes_lineaires()
    {
        var color = LightingColor.From(255, 57, 255, 20);

        Assert.Equal(57, color.R);
        Assert.Equal(1.0, color.ScA);
        Assert.Equal(0.040915199, color.ScR, precision: 7);
        Assert.Equal(1.0, color.ScG, precision: 7);
        Assert.Equal(0.006995411, color.ScB, precision: 7);
    }
}
