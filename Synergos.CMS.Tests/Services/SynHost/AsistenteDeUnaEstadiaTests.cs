using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.SynHost;
using Synergos.CMS.Web.Services.SynHost;

namespace Synergos.CMS.Tests.Services.SynHost;

/// <summary>
/// El asistente de hotel de UNA estadía del catálogo (D-006-H1): el editor elige la estadía y el asistente toma su
/// nombre y su slug, que limita la búsqueda a sus habitaciones. Sin estadía, lo de siempre.
/// </summary>
public sealed class AsistenteDeUnaEstadiaTests
{
    private static readonly Guid Resort = Guid.Parse("5b3a1c2e-7d4f-4a6b-9c8d-0e1f2a3b4c5d");

    private static BookingWizardProps Resolver(params (string Alias, object? Valor)[] bloque)
    {
        var negocio = Substitute.For<INegocioDelSitio<NegocioDeBookingWizard>>();
        negocio.Actual().Returns(new NegocioDeBookingWizard("/api/booking", CaminoDeCompra.Directa));
        var caminos = Substitute.For<ICaminoDeLosFlujos>();
        caminos.Decidir(Arg.Any<string>(), Arg.Any<string?>()).Returns(CaminoDeCompra.Directa);
        return new BookingWizardResolutor(ElementoFalso.Fallback, negocio, caminos, NullLogger<BookingWizardResolutor>.Instance)
            .Resolver(ElementoFalso.Con(bloque)).Props;
    }

    [Fact] // happy: la estadía elegida pone el nombre y el slug
    public void Con_una_estadia_el_asistente_lleva_su_nombre_y_su_slug()
    {
        var estadia = ElementoFalso.Ficha(Resort, "Torre Bocagrande", ("staySlug", " CTG-Bocagrande "), ("stayName", "Torre Bocagrande Beach Resort"));

        var props = Resolver(("estadia", estadia), ("destinationLabel", "Hoteles SynergosLabs"));

        Assert.Equal("Torre Bocagrande Beach Resort", props.DestinationLabel);
        Assert.Equal("ctg-bocagrande", props.Stay);
    }

    [Fact] // empty: sin estadía, lo de siempre
    public void Sin_estadia_queda_la_etiqueta_del_bloque_y_ninguna_estadia()
    {
        var props = Resolver(("destinationLabel", "Hoteles SynergosLabs"));

        Assert.Equal("Hoteles SynergosLabs", props.DestinationLabel);
        Assert.Null(props.Stay);
    }

    [Fact] // filter: una página que no es una estadía (sin slug) no cuenta
    public void Una_pagina_que_no_es_una_estadia_no_cuenta()
    {
        var pagina = ElementoFalso.Ficha(Guid.NewGuid(), "Contacto", ("stayName", "No soy una estadía"));

        var props = Resolver(("estadia", pagina), ("destinationLabel", "Hoteles SynergosLabs"));

        Assert.Equal("Hoteles SynergosLabs", props.DestinationLabel);
        Assert.Null(props.Stay);
    }

    [Fact] // 006, vuelta 3: en la PÁGINA de una estadía el elemento es la estadía misma
    public void En_la_pagina_de_una_estadia_el_asistente_lleva_esa_estadia()
    {
        var pagina = ElementoFalso.Ficha(Resort, "Casa Getsemaní", ("staySlug", "ctg-getsemani"), ("stayName", "Casa Getsemaní Boutique"));
        var tipo = Substitute.For<Umbraco.Cms.Core.Models.PublishedContent.IPublishedContentType>();
        tipo.Alias.Returns("stayListing");
        pagina.ContentType.Returns(tipo);
        var negocio = Substitute.For<INegocioDelSitio<NegocioDeBookingWizard>>();
        negocio.Actual().Returns(new NegocioDeBookingWizard("/api/booking", CaminoDeCompra.Directa));
        var caminos = Substitute.For<ICaminoDeLosFlujos>();
        caminos.Decidir(Arg.Any<string>(), Arg.Any<string?>()).Returns(CaminoDeCompra.Directa);

        var props = new BookingWizardResolutor(ElementoFalso.Fallback, negocio, caminos, NullLogger<BookingWizardResolutor>.Instance)
            .Resolver(pagina).Props;

        Assert.Equal("Casa Getsemaní Boutique", props.DestinationLabel);
        Assert.Equal("ctg-getsemani", props.Stay);
    }
}
