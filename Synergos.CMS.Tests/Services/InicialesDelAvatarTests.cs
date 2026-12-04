using FluentAssertions;
using Synergos.CMS.Web.Services;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// Las iniciales de la ficha del artículo con la regla de <c>syn-avatar</c> del feed (D-016-C2): primera letra de la
/// primera palabra y de la última. El caso que la distingue de la regla del listado del catálogo es el conector en
/// medio: «Fogón de Casa» es FC, no FD.
/// </summary>
public class InicialesDelAvatarTests
{
    [Theory]
    [InlineData("Fogón de Casa", "FC")]
    [InlineData("Bolsillo en Orden", "BO")]
    [InlineData("Mochila y Mapa", "MM")]
    [InlineData("Equipo SynergosLabs", "ES")]
    [InlineData("  ana  ", "A")]
    [InlineData("Ángela María Ruiz", "ÁR")]
    public void Toma_la_primera_y_la_ultima_palabra(string nombre, string esperado)
        => InicialesDelAvatar.De(nombre).Should().Be(esperado);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Sin_nombre_dice_interrogacion_como_el_feed(string? nombre)
        => InicialesDelAvatar.De(nombre).Should().Be("?");
}
