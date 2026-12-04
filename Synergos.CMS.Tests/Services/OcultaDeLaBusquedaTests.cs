using NSubstitute;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// «Ocultar de búsqueda» saca la página de TODA búsqueda (D-SEO-1): del sitemap y de los motores (<c>noindex,follow</c>
/// en el head), con la misma pieza que lee el buscador del sitio.
/// </summary>
/// <remarks>
/// Medido en la real antes del cambio: la agenda del personal de Booking y «Mi reserva» de Hoteles llevaban la marca y
/// salían en el sitemap, en <c>/api/search</c> y con <c>index,follow</c>.
/// </remarks>
public sealed class OcultaDeLaBusquedaTests
{
    private static readonly IPublishedValueFallback Fallback = new NoopPublishedValueFallback();

    private static IPublishedContent Pagina(int? plantilla, bool? oculta)
    {
        var nodo = Substitute.For<IPublishedContent>();
        nodo.TemplateId.Returns(plantilla);
        if (oculta is { } valor)
        {
            var marca = Substitute.For<IPublishedProperty>();
            marca.HasValue(Arg.Any<string?>(), Arg.Any<string?>()).Returns(valor);
            marca.GetValue(Arg.Any<string?>(), Arg.Any<string?>()).Returns(valor);
            nodo.GetProperty(OcultaDeLaBusqueda.Alias).Returns(marca);
        }
        else
        {
            nodo.GetProperty(OcultaDeLaBusqueda.Alias).Returns((IPublishedProperty?)null);
        }

        return nodo;
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(null, false)]
    public void La_marca_dice_si_esta_oculta_y_sin_la_propiedad_no_lo_esta(bool? marca, bool oculta)
        => Assert.Equal(oculta, OcultaDeLaBusqueda.Es(Pagina(1062, marca), Fallback));

    [Fact]
    public void Sin_nodo_no_hay_nada_que_ocultar()
        => Assert.False(OcultaDeLaBusqueda.Es(null, Fallback));

    [Theory]
    [InlineData(1062, false, true)]
    [InlineData(1062, null, true)]
    [InlineData(1062, true, false)]
    [InlineData(null, false, false)]
    public void Al_sitemap_entra_la_pagina_que_no_esta_oculta(int? plantilla, bool? marca, bool entra)
        => Assert.Equal(entra, SitemapController.Entra(Pagina(plantilla, marca), Fallback));

    [Theory]
    [InlineData(true, null, "noindex,follow")]
    [InlineData(true, "index,follow", "noindex,follow")]
    [InlineData(false, null, "index,follow")]
    [InlineData(false, "  ", "index,follow")]
    [InlineData(false, "noindex,nofollow", "noindex,nofollow")]
    public void El_head_dice_noindex_si_esta_oculta_sin_importar_lo_declarado(bool oculta, string? declarado, string robots)
        => Assert.Equal(robots, OcultaDeLaBusqueda.Robots(oculta, declarado));
}
