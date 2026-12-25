using Inspection.Drawings;

namespace Inspection.Tests;

/// <summary>
/// Layer names in the style of a bound MEP drawing (Georgian sheet names in Latin letters, Turkish and English layer names).
/// All invented for the tests; none is copied from a client's drawing.
/// </summary>
public class LayerGuessTests
{
    [Theory]
    [InlineData("Sartuli_Gatboba$0$PIPE-H2", "heating")]
    [InlineData("Sartuli_Gatboba$0$QVABI 24KW", "heating")]
    [InlineData("Sartuli_Ckali$0$WATER-PIPE-W2", "water")]
    // Turkish "cold water" and "hot water": "PIPE-SOGUK" must not read as a sewer pipe ("pipe-s").
    [InlineData("Sartuli_Ckali$0$PIPE-SOGUK SU 2", "water")]
    [InlineData("PIPE-SICAK SU 2", "water")]
    // Domestic water drawn on the fire sheet is still water.
    [InlineData("Saxuravi_Xandzari$0$DOMESTIC PIPE 2", "water")]
    [InlineData("DOMESTIC HOT WATER", "water")]
    // Hot water of the heating is heating; domestic drains are sewer.
    [InlineData("HEATING HOT WATER FLOW", "heating")]
    [InlineData("KALORIFER SICAK SU", "heating")]
    [InlineData("DOMESTIC SEWER", "sewer")]
    [InlineData("DOMESTIC WASTE", "sewer")]
    [InlineData("Sartuli_Kanalizacia$0$SEWER-PIPE-S2", "sewer")]
    [InlineData("Saxuravi_Xandzari$0$SPR-PIPE 25", "fire")]
    [InlineData("Sartuli_Saxandzro Ventilacia$0$SHAFT 3", "smoke")]
    [InlineData("Saxuravi_Ventilacia$0$GAMCOVI 2", "ventilation")]
    [InlineData("PIPE-C2", "cooling")]
    [InlineData("02 - EL", "electrical")]
    [InlineData("ELEQTROOBA KALAMI 2", "electrical")]
    public void Layers_get_their_system(string layer, string system)
    {
        var m = LayerGuess.For(layer);
        Assert.Equal(system, m.System);
        Assert.Equal(system == "electrical" ? LayerCategory.Cables : LayerCategory.Pipes, m.Category);
    }

    [Theory]
    [InlineData("Sartuli_Gatboba$0$A-FLOR-STRS")]
    [InlineData("Sartuli_Saxandzro Ventilacia$0$X-Anno-Note")]
    [InlineData("02 - AVEJI")]
    public void Copies_of_the_architects_drawing_and_notes_are_ignored(string layer) =>
        Assert.Equal(LayerCategory.Ignore, LayerGuess.For(layer).Category);

    [Theory]
    [InlineData("Sartuli_Gatboba$0$PIPE-H2", "PIPE-H2")]
    [InlineData("Sartuli_Ckali$0$gegma5$0$_PUMP-1", "PUMP-1")]
    [InlineData("02 - EL", "02 - EL")]
    public void Tail_is_the_layers_own_name(string layer, string tail) => Assert.Equal(tail, LayerGuess.Tail(layer));
}
