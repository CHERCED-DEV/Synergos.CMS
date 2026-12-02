using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Controllers;
using static Synergos.CMS.Tests.Controllers.Lecturas.LecturasDePrueba;

namespace Synergos.CMS.Tests.Controllers.Lecturas;

/// <summary>
/// La agenda de Eventos en el catálogo genérico (D-VERT-3, tanda 1): <c>api/lecturas/eventos/catalogo</c> lista lo que
/// lista la app —con lo que publicó el organizador encima del contenido— y la ficha trae la fecha, el lugar y cada
/// localidad.
/// </summary>
public sealed class LecturaDeEventosContractTests
{
    private const string Cop = "COP";

    private static LecturaDelCatalogoController Controlador(IEventCatalogProvider eventos, string? query = null)
    {
        var controlador = new LecturaDelCatalogoController(
            new[] { CatalogoDeEventos.Lectura(eventos, new CatalogSettings(), Precios()) });
        var http = new DefaultHttpContext();
        if (query is not null)
        {
            http.Request.QueryString = new QueryString(query);
        }

        controlador.ControllerContext = new ControllerContext { HttpContext = http };
        return controlador;
    }

    /// <summary>
    /// La versión del organizador gana a la del <c>eventPage</c>, y lo que él publicó sin contenido detrás también se
    /// lista: es la agenda de la app, no la fuente de contenido sola.
    /// </summary>
    [Fact]
    public async Task Lista_la_agenda_de_la_app_con_lo_que_publico_el_organizador_encima()
    {
        var almacen = new InMemoryJsonEntityStore();
        var agenda = new CatalogEventCatalogProvider(new Contenido(Evento("festival", "Del contenido")), almacen);
        await agenda.PublishEventAsync(Evento("festival", "Del organizador"));
        await agenda.PublishEventAsync(Evento("solo-del-organizador", "Nuevo"));

        var porId = Wire(await Controlador(agenda).Listado("eventos", null, null, null, null, default))
            .GetProperty("elementos").EnumerateArray().ToDictionary(e => e.GetProperty("id").GetString()!);

        Assert.Equal("Del organizador", porId["festival"].GetProperty("titulo").GetString());
        Assert.True(porId.ContainsKey("solo-del-organizador"));
        Assert.Equal(
            (await agenda.SearchAsync(null)).Select(e => e.Id).OrderBy(i => i, StringComparer.Ordinal),
            porId.Keys.OrderBy(i => i, StringComparer.Ordinal));
    }

    [Fact]
    public async Task La_tarjeta_y_la_ficha_traen_la_fecha_y_el_lugar_y_la_ficha_cada_localidad()
    {
        var agenda = new CatalogEventCatalogProvider(new Contenido(Evento("festival", "Festival")), new InMemoryJsonEntityStore());

        var tarjeta = Wire(await Controlador(agenda).Listado("eventos", null, null, null, null, default))
            .GetProperty("elementos")[0];
        var ficha = Wire(await Controlador(agenda).Ficha("eventos", "festival", default));

        foreach (var elemento in new[] { tarjeta, ficha.GetProperty("elemento") })
        {
            var atributos = elemento.GetProperty("atributos");
            Assert.Equal("2026-07-12T20:00:00.0000000-05:00", atributos.GetProperty("fecha").GetString());
            Assert.Equal("Parque Simón Bolívar", atributos.GetProperty("lugar").GetString());
            Assert.Equal("Bogotá", atributos.GetProperty("ciudad").GetString());
            Assert.Equal(180_000m, elemento.GetProperty("precio").GetProperty("monto").GetDecimal());
        }

        Assert.Equal("La descripción del evento", ficha.GetProperty("descripcion").GetString());
        var localidad = Assert.Single(ficha.GetProperty("opciones").EnumerateArray());
        Assert.Equal("General", localidad.GetProperty("titulo").GetString());
        Assert.Equal(180_000m, localidad.GetProperty("precio").GetProperty("monto").GetDecimal());
        Assert.Equal(420, localidad.GetProperty("disponibles").GetInt32());
        Assert.Equal(404, Estado(await Controlador(agenda).Ficha("eventos", "no-existe", default)));
    }

    /// <summary>Un precio desde en cero no es un dato: la tarjeta no lo pinta.</summary>
    [Fact]
    public async Task Sin_precio_desde_no_viaja_un_cero()
    {
        var gratis = Evento("charla", "Charla") with { Summary = Evento("charla", "Charla").Summary with { PriceFrom = 0m } };
        var agenda = new CatalogEventCatalogProvider(new Contenido(gratis), new InMemoryJsonEntityStore());

        var tarjeta = Wire(await Controlador(agenda).Listado("eventos", null, null, null, null, default))
            .GetProperty("elementos")[0];

        Assert.Equal(JsonValueKind.Null, tarjeta.GetProperty("precio").ValueKind);
    }

    private static EventDetail Evento(string slug, string titulo) => new(
        Summary: new EventSummary(
            Id: slug,
            Slug: slug,
            Title: titulo,
            Category: "Música",
            City: "Bogotá",
            Venue: "Parque Simón Bolívar",
            StartUtc: new DateTimeOffset(2026, 7, 12, 20, 0, 0, TimeSpan.FromHours(-5)),
            ImageUrl: string.Empty,
            PriceFrom: 180_000m,
            Currency: Cop,
            Mode: "general"),
        Description: "La descripción del evento",
        Organizer: "Synergos Live",
        Tiers: new[] { new EventTier("general", "General", 180_000m, Cop, 500, 420, 10) },
        SeatMap: null);

    private sealed class Contenido(params EventDetail[] eventos) : ICatalogSource<EventDetail>
    {
        public Task<IReadOnlyList<EventDetail>> GetAllAsync(string? scope = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<EventDetail>>(eventos);
    }
}
