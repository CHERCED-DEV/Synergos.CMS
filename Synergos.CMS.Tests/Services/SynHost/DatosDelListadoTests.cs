using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Services.Listados;
using Synergos.CMS.Web.Services.SynHost;

namespace Synergos.CMS.Tests.Services.SynHost;

/// <summary>
/// El JSON-LD de un listado (D-016-Z6): un Event por fila de la cartelera y un Course por fila del catálogo, con lo que la
/// fila muestra. Sale junto al tag, donde la página pinta esas filas.
/// </summary>
public sealed class DatosDelListadoTests
{
    private static readonly TimeZoneInfo Bogota = new ListadosSettings().Zona()!;

    private static PeticionDelListado Peticion()
        => new(null, new CultureInfo("es-CO"), Bogota, (_, respaldo) => respaldo);

    private static EventSummary Evento(string titulo, DateTimeOffset inicio, decimal desde = 90_000m, string moneda = "COP", string lugar = "Teatro Colón")
        => new(titulo, titulo, titulo, "Música", "Bogotá", lugar, inicio, "", desde, moneda, "general");

    private static CourseSummary Curso(string titulo, decimal precio, bool gratis, string moneda = "COP", int minutos = 90)
        => new(titulo, titulo, "Resumen", "Diseño", "Principiante", "Instructora", null, precio, moneda, gratis, 4.8, 3, minutos);

    private sealed class RelojFijo(DateTimeOffset ahora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => ahora;
    }

    [Fact]
    public void Un_evento_dice_su_nombre_su_dia_en_la_zona_del_sitio_su_lugar_y_su_precio_desde()
    {
        // 03:00 UTC del 5 de octubre es el 4 en Bogotá: el día que la fila muestra.
        var json = DatosDelListado.Evento(Evento("Conferencia de datos", new DateTimeOffset(2026, 10, 5, 3, 0, 0, TimeSpan.Zero)), Bogota);

        Assert.Equal("Event", (string?)json["@type"]);
        Assert.Equal("Conferencia de datos", (string?)json["name"]);
        Assert.Equal("2026-10-04", (string?)json["startDate"]);
        Assert.Equal("Teatro Colón", (string?)json["location"]!["name"]);
        Assert.Equal("Bogotá", (string?)json["location"]!["address"]!["addressLocality"]);
        Assert.Equal("AggregateOffer", (string?)json["offers"]!["@type"]);
        Assert.Equal("90000", (string?)json["offers"]!["lowPrice"]);
        Assert.Equal("COP", (string?)json["offers"]!["priceCurrency"]);
    }

    [Theory]
    [InlineData(0, "COP")]
    [InlineData(90_000, "")]
    public void Un_evento_sin_precio_o_sin_moneda_no_anuncia_oferta(int desde, string moneda)
    {
        var json = DatosDelListado.Evento(Evento("Sin oferta", new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero), desde, moneda), Bogota);

        Assert.Null(json["offers"]);
    }

    [Fact]
    public void Un_evento_sin_sala_toma_la_ciudad_como_lugar()
    {
        var json = DatosDelListado.Evento(Evento("Al aire libre", new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero), lugar: ""), Bogota);

        Assert.Equal("Bogotá", (string?)json["location"]!["name"]);
    }

    [Fact]
    public void Un_curso_dice_su_nombre_su_nivel_su_duracion_y_su_precio()
    {
        var pago = DatosDelListado.Curso(Curso("Design Systems", 180_000m, gratis: false));
        var gratis = DatosDelListado.Curso(Curso("Introducción", 0m, gratis: true));
        var sinMoneda = DatosDelListado.Curso(Curso("Sin moneda", 180_000m, gratis: false, moneda: ""));

        Assert.Equal("Course", (string?)pago["@type"]);
        Assert.Equal("Principiante", (string?)pago["educationalLevel"]);
        Assert.Equal("PT90M", (string?)pago["timeRequired"]);
        Assert.Equal("180000", (string?)pago["offers"]!["price"]);
        Assert.Equal("0", (string?)gratis["offers"]!["price"]);
        Assert.Null(sinMoneda["offers"]);
    }

    [Fact]
    public void Sin_filas_no_hay_grafo()
    {
        Assert.Null(DatosDelListado.Grafo([]));
    }

    [Fact]
    public void La_cartelera_da_un_Event_por_cada_evento_que_lista_y_ninguno_por_el_que_ya_paso()
    {
        var catalogo = Substitute.For<IEventCatalogProvider>();
        catalogo.SearchAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new List<EventSummary>
        {
            Evento("Concierto de agosto", new DateTimeOffset(2026, 8, 15, 19, 0, 0, TimeSpan.Zero)),
            Evento("Festival de jazz", new DateTimeOffset(2026, 12, 14, 20, 0, 0, TimeSpan.Zero)),
            Evento("Conferencia de datos", new DateTimeOffset(2026, 10, 5, 3, 0, 0, TimeSpan.Zero)),
        });
        var fuente = new EventosDelCatalogo(catalogo, new RelojFijo(new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero)));

        var filas = fuente.Filas(Peticion());
        using var grafo = JsonDocument.Parse(((IFuenteDeListado)fuente).DatosEstructurados(Peticion())!);

        var nombres = grafo.RootElement.GetProperty("@graph").EnumerateArray().Select(e => e.GetProperty("name").GetString());
        Assert.Equal(filas.Select(f => f.Title), nombres);
        Assert.Equal("https://schema.org", grafo.RootElement.GetProperty("@context").GetString());
    }

    [Fact]
    public void El_resolver_escribe_el_JSON_LD_de_la_fuente_junto_al_tag_y_nada_si_la_fuente_no_tiene()
    {
        var catalogo = Substitute.For<ICourseCatalogProvider>();
        catalogo.SearchAsync(Arg.Any<CourseQuery>(), Arg.Any<CancellationToken>())
            .Returns(new CourseSearchResult([Curso("Design Systems", 180_000m, gratis: false)], 1));
        var conDatos = Resolutor(new CursosDelCatalogo(catalogo)).Resolver(ElementoFalso.Con(("fuente", "cursos")));

        var inmuebles = Substitute.For<IPropertyCatalogProvider>();
        inmuebles.SearchAsync(Arg.Any<PropertyQuery>(), Arg.Any<CancellationToken>()).Returns(new PropertySearchResult(
        [
            new PropertyListing("p1", "p1", "Apartamento en Chicó", "sale", "apartamento", 850_000_000m, "COP", "Bogotá", "Chicó", 3, 2, 98, 6, 0, 0, "/media/p1.jpg"),
        ], []));
        var sinDatos = Resolutor(new InmueblesDelCatalogo(inmuebles)).Resolver(ElementoFalso.Con(("fuente", "inmuebles")));

        Assert.Contains("\"Course\"", conDatos.DatosEstructurados, StringComparison.Ordinal);
        Assert.Null(sinDatos.DatosEstructurados);
    }

    private static DataGridResolutor Resolutor(IFuenteDeListado fuente)
        => new(
            ElementoFalso.Fallback,
            [fuente],
            ElementoFalso.Diccionario(),
            Options.Create(new ListadosSettings()),
            NullLogger<DataGridResolutor>.Instance,
            new HttpContextAccessor { HttpContext = new DefaultHttpContext() });
}
