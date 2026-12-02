using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Controllers;
using static Synergos.CMS.Tests.Controllers.Lecturas.LecturasDePrueba;

namespace Synergos.CMS.Tests.Controllers.Lecturas;

/// <summary>
/// Los trámites de Gobierno y los inmuebles de Propiedades en el catálogo genérico (D-VERT-3, tanda 1). Las tarjetas no
/// mienten: un trámite gratuito no lleva precio, y un canon de arriendo dice que es por mes.
/// </summary>
public sealed class LecturaDeTramitesYPropiedadesContractTests
{
    private static LecturaDelCatalogoController Controlador(ILecturaDelCatalogo lectura)
    {
        var controlador = new LecturaDelCatalogoController(new[] { lectura });
        controlador.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controlador;
    }

    /// <summary>Lo que lista el portal, en su orden: la misma fachada, el mismo descriptor.</summary>
    [Fact]
    public async Task Los_tramites_son_los_del_portal_en_su_orden()
    {
        var portal = new StubTramiteCatalogProvider();

        var generico = Wire(await Controlador(Gobierno(portal)).Listado("gobierno", null, null, null, 50, default));

        Assert.Equal(
            (await portal.SearchAsync(null, null)).Select(t => t.Id),
            generico.GetProperty("elementos").EnumerateArray().Select(e => e.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Un_tramite_gratuito_va_sin_precio_y_uno_con_tasa_la_lleva_en_pesos()
    {
        var portal = new StubTramiteCatalogProvider();
        var todos = await portal.SearchAsync(null, null);
        var gratuito = todos.First(t => t.FeeMinor <= 0);
        var conTasa = todos.First(t => t.FeeMinor > 0);

        var porId = Wire(await Controlador(Gobierno(portal)).Listado("gobierno", null, null, null, 50, default))
            .GetProperty("elementos").EnumerateArray().ToDictionary(e => e.GetProperty("id").GetString()!);

        Assert.Equal(JsonValueKind.Null, porId[gratuito.Id].GetProperty("precio").ValueKind);
        Assert.Equal("si", porId[gratuito.Id].GetProperty("atributos").GetProperty("gratis").GetString());
        Assert.Equal(conTasa.FeeMinor, porId[conTasa.Id].GetProperty("precio").GetProperty("monto").GetDecimal());
        Assert.False(porId[conTasa.Id].GetProperty("atributos").TryGetProperty("gratis", out _));
        Assert.Equal(conTasa.Agency, porId[conTasa.Id].GetProperty("atributos").GetProperty("entidad").GetString());
    }

    [Fact]
    public async Task La_ficha_del_tramite_trae_su_descripcion_y_uno_que_no_existe_es_404()
    {
        var portal = new StubTramiteCatalogProvider();
        var uno = (await portal.SearchAsync(null, null))[0];
        var detalle = await portal.GetAsync(uno.Id);

        var ficha = Wire(await Controlador(Gobierno(portal)).Ficha("gobierno", uno.Id, default));

        Assert.Equal(uno.Id, ficha.GetProperty("elemento").GetProperty("id").GetString());
        Assert.Equal(detalle!.Description, ficha.GetProperty("descripcion").GetString());
        Assert.Equal(404, Estado(await Controlador(Gobierno(portal)).Ficha("gobierno", "no-existe", default)));
    }

    /// <summary>Lo que lista el buscador de inmuebles, en su orden.</summary>
    [Fact]
    public async Task Los_inmuebles_son_los_del_buscador_en_su_orden()
    {
        var buscador = new StubPropertyCatalogProvider();

        var generico = Wire(await Controlador(Propiedades(buscador)).Listado("propiedades", null, null, null, 50, default));

        Assert.Equal(
            (await buscador.SearchAsync(new PropertyQuery())).Listings.Select(l => l.Id),
            generico.GetProperty("elementos").EnumerateArray().Select(e => e.GetProperty("id").GetString()));
    }

    /// <summary>
    /// El catálogo escribe la operación <c>arriendo</c>/<c>venta</c> y la API de la app la traduce a <c>rent</c>/<c>sale</c>:
    /// un arriendo, en cualquiera de las dos grafías, dice que su precio es por mes; una venta, no.
    /// </summary>
    [Theory]
    [InlineData("rent", true)]
    [InlineData("arriendo", true)]
    [InlineData("sale", false)]
    [InlineData("venta", false)]
    public async Task Un_canon_de_arriendo_dice_que_es_por_mes_y_una_venta_no(string operacion, bool esPorMes)
    {
        var buscador = Substitute.For<IPropertyCatalogProvider>();
        buscador.SearchAsync(Arg.Any<PropertyQuery>(), Arg.Any<CancellationToken>())
            .Returns(new PropertySearchResult(new[] { Inmueble("apto", operacion) }, []));

        var tarjeta = Wire(await Controlador(Propiedades(buscador)).Listado("propiedades", null, null, null, null, default))
            .GetProperty("elementos")[0];

        Assert.Equal(3_800_000m, tarjeta.GetProperty("precio").GetProperty("monto").GetDecimal());
        Assert.Equal(operacion, tarjeta.GetProperty("atributos").GetProperty("operacion").GetString());
        Assert.Equal(esPorMes, tarjeta.GetProperty("atributos").TryGetProperty("periodo", out var periodo) && periodo.GetString() == "mes");
    }

    private static PropertyListing Inmueble(string id, string operacion) => new(
        Id: id, Slug: id, Title: "Apartamento en El Poblado", Operation: operacion, Type: "apartamento",
        Price: 3_800_000m, Currency: "COP", City: "Medellín", Neighborhood: "El Poblado", Beds: 2, Baths: 2, AreaM2: 85,
        Stratum: 5, Lat: 6.2, Lng: -75.5, ImageUrl: string.Empty);

    private static ILecturaDelCatalogo Gobierno(ITramiteCatalogProvider portal)
        => CatalogoDeGobierno.Lectura(portal, new CatalogSettings(), Precios());

    private static ILecturaDelCatalogo Propiedades(IPropertyCatalogProvider buscador)
        => CatalogoDePropiedades.Lectura(buscador, new CatalogSettings(), Precios());
}
