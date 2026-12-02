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
/// Los alojamientos de Viajes en el catálogo genérico (D-VERT-3, tanda 1): sin precio, porque el de una estadía sale con
/// fechas, y con la calificación sólo si hay opiniones.
/// </summary>
public sealed class LecturaDeEstadiasContractTests
{
    private static LecturaDelCatalogoController Controlador(ICatalogSource<StayDetail> fuente, string? query = null)
    {
        var controlador = new LecturaDelCatalogoController(new[] { CatalogoDeEstadias.Lectura(fuente, new CatalogSettings()) });
        var http = new DefaultHttpContext();
        if (query is not null)
        {
            http.Request.QueryString = new QueryString(query);
        }

        controlador.ControllerContext = new ControllerContext { HttpContext = http };
        return controlador;
    }

    /// <summary>
    /// Con <c>demo</c> la app saca las estadías de la muestra del stub; la lectura lista esas, todas, también las dos que
    /// no tienen habitación en la búsqueda (sólo ficha). Es el alojamiento, no la oferta.
    /// </summary>
    [Fact]
    public async Task Lista_los_alojamientos_de_la_muestra_sin_precio_ninguno()
    {
        var muestra = new StubStayContentProvider();

        var elementos = Wire(await Controlador(muestra).Listado("viajes", null, null, null, 50, default))
            .GetProperty("elementos").EnumerateArray().ToList();

        Assert.Equal(
            (await muestra.GetAllAsync()).Select(s => s.StayId).OrderBy(i => i, StringComparer.Ordinal),
            elementos.Select(e => e.GetProperty("id").GetString()!).OrderBy(i => i, StringComparer.Ordinal));
        Assert.Equal(6, elementos.Count);
        Assert.All(elementos, e => Assert.Equal(JsonValueKind.Null, e.GetProperty("precio").ValueKind));
    }

    [Fact]
    public async Task La_calificacion_viaja_solo_si_sale_de_opiniones()
    {
        var fuente = Substitute.For<ICatalogSource<StayDetail>>();
        fuente.GetAllAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new[]
        {
            Estadia("con", new StayReviewSummary(4.6, 12, "Buen desayuno", [])),
            Estadia("sin", new StayReviewSummary(0, 0, string.Empty, [])),
        });

        var porId = Wire(await Controlador(fuente).Listado("viajes", null, null, null, null, default))
            .GetProperty("elementos").EnumerateArray().ToDictionary(e => e.GetProperty("id").GetString()!);

        Assert.Equal(12, porId["con"].GetProperty("calificacion").GetProperty("cantidad").GetInt32());
        Assert.Equal(JsonValueKind.Null, porId["sin"].GetProperty("calificacion").ValueKind);
    }

    [Fact]
    public async Task Se_refina_por_destino_y_la_ficha_trae_la_galeria()
    {
        var muestra = new StubStayContentProvider();
        var cartagena = (await muestra.GetAllAsync()).Where(s => s.City == "Cartagena").Select(s => s.StayId).ToList();

        var porDestino = Wire(await Controlador(muestra, "?filtro.ciudad=Cartagena").Listado("viajes", null, null, null, null, default));
        var ficha = Wire(await Controlador(muestra).Ficha("viajes", cartagena[0], default));

        Assert.NotEmpty(cartagena);
        Assert.Equal(
            cartagena.OrderBy(i => i, StringComparer.Ordinal),
            porDestino.GetProperty("elementos").EnumerateArray().Select(e => e.GetProperty("id").GetString()!).OrderBy(i => i, StringComparer.Ordinal));
        Assert.True(ficha.GetProperty("imagenes").GetArrayLength() > 0);
        Assert.Equal(404, Estado(await Controlador(muestra).Ficha("viajes", "no-existe", default)));
    }

    private static StayDetail Estadia(string id, StayReviewSummary opiniones) => new(
        StayId: id, Name: "Casa " + id, City: "Cartagena", Region: "Bolívar", Address: "Calle 1", Description: "Una casa",
        Gallery: ["/media/estadias/" + id + ".jpg"], Amenities: [], Specs: [], Geo: new StayGeo(10.4, -75.5), Reviews: opiniones,
        RoomTypeCodes: []);
}

/// <summary>
/// Las cuatro verticales de la tanda 1 contestan en <c>api/lecturas/{vertical}/catalogo</c> (antes, 404), y la consulta
/// de control no casa nada: sin ese cero, un filtro mal leído devolvería todo y parecería que funciona.
/// </summary>
public sealed class LecturasDeLaTandaUnoContractTests
{
    public static TheoryData<string> Verticales => new() { "eventos", "gobierno", "propiedades", "viajes" };

    private static LecturaDelCatalogoController Controlador()
    {
        var lecturas = new ILecturaDelCatalogo[]
        {
            CatalogoDeEventos.Lectura(new StubEventCatalogProvider(), new CatalogSettings(), Precios()),
            CatalogoDeGobierno.Lectura(new StubTramiteCatalogProvider(), new CatalogSettings(), Precios()),
            CatalogoDePropiedades.Lectura(new StubPropertyCatalogProvider(), new CatalogSettings(), Precios()),
            CatalogoDeEstadias.Lectura(new StubStayContentProvider(), new CatalogSettings()),
        };
        var controlador = new LecturaDelCatalogoController(lecturas);
        controlador.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controlador;
    }

    [Theory]
    [MemberData(nameof(Verticales))]
    public async Task Contesta_con_su_catalogo_y_la_consulta_de_control_da_cero(string vertical)
    {
        var todos = Wire(await Controlador().Listado(vertical, null, null, null, null, default));
        var control = Wire(await Controlador().Listado(vertical, "xxnoexiste", null, null, null, default));

        Assert.True(todos.GetProperty("total").GetInt32() > 0, $"{vertical}: el listado vino vacío.");
        Assert.Equal(0, control.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Una_vertical_sin_lectura_sigue_en_404()
    {
        Assert.Equal(404, Estado(await Controlador().Listado("hoteles", null, null, null, null, default)));
    }
}
