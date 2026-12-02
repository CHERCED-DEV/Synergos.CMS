using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services.Lecturas;
using static Synergos.CMS.Tests.Controllers.Lecturas.LecturasDePrueba;

namespace Synergos.CMS.Tests.Controllers.Lecturas;

/// <summary>
/// Educación, Alquiler y Booking en el catálogo genérico (D-VERT-3, tanda 2). Las tarjetas no mienten: un curso gratuito
/// no lleva precio ni una estrella sin opiniones; una tarifa por día dice que es por día; un servicio con un precio que no
/// es inequívoco sale sin precio.
/// </summary>
public sealed class LecturasDeLaTandaDosContractTests
{
    private static LecturaDelCatalogoController Controlador(ILecturaDelCatalogo lectura, string? query = null)
    {
        var controlador = new LecturaDelCatalogoController(new[] { lectura });
        var http = new DefaultHttpContext();
        if (query is not null)
        {
            http.Request.QueryString = new QueryString(query);
        }

        controlador.ControllerContext = new ControllerContext { HttpContext = http };
        return controlador;
    }

    // ── Educación ────────────────────────────────────────────────────────────

    /// <summary>Lo que lista la academia, en su orden: la misma fachada, el mismo descriptor.</summary>
    [Fact]
    public async Task Los_cursos_son_los_de_la_academia_en_su_orden()
    {
        var academia = Academia(Curso("c-arq", "Arquitectura limpia", "Avanzado"), Curso("c-ing", "Inglés", "Principiante"));

        var generico = Wire(await Controlador(Educacion(academia)).Listado("educacion", null, null, null, 50, default));

        Assert.Equal(
            (await academia.SearchAsync(new CourseQuery())).Courses.Select(c => c.Id),
            generico.GetProperty("elementos").EnumerateArray().Select(e => e.GetProperty("id").GetString()));
    }

    /// <summary>
    /// El nivel con LA regla de la academia (<see cref="CatalogoDeEducacion.NivelDelCatalogo"/>): <c>advanced</c> y
    /// <c>Avanzado</c> traen los mismos cursos.
    /// </summary>
    [Theory]
    [InlineData("advanced")]
    [InlineData("Avanzado")]
    [InlineData("avanzado")]
    public async Task El_filtro_de_nivel_habla_el_vocabulario_de_la_api_y_el_del_catalogo(string nivel)
    {
        var academia = Academia(Curso("c-arq", "Arquitectura limpia", "Avanzado"), Curso("c-ing", "Inglés", "Principiante"));

        var listado = Wire(await Controlador(Educacion(academia), "?filtro.level=" + nivel).Listado("educacion", null, null, null, null, default));

        Assert.Equal(new[] { "c-arq" }, listado.GetProperty("elementos").EnumerateArray().Select(e => e.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Un_curso_gratuito_va_sin_precio_y_ninguno_lleva_estrellas_sin_opiniones()
    {
        var academia = Academia(
            Curso("c-gratis", "Gratis", "Principiante") with { IsFree = true, Price = 0m, Rating = 4.8 },
            Curso("c-pago", "Pago", "Intermedio") with { Rating = 4.5 });

        var porId = Wire(await Controlador(Educacion(academia)).Listado("educacion", null, null, null, null, default))
            .GetProperty("elementos").EnumerateArray().ToDictionary(e => e.GetProperty("id").GetString()!);

        Assert.Equal(JsonValueKind.Null, porId["c-gratis"].GetProperty("precio").ValueKind);
        Assert.Equal("si", porId["c-gratis"].GetProperty("atributos").GetProperty("gratis").GetString());
        Assert.Equal(390_000m, porId["c-pago"].GetProperty("precio").GetProperty("monto").GetDecimal());
        Assert.All(porId.Values, e => Assert.Equal(JsonValueKind.Null, e.GetProperty("calificacion").ValueKind));
    }

    [Fact]
    public async Task La_ficha_del_curso_trae_su_descripcion_y_sus_planes()
    {
        var curso = Curso("c-arq", "Arquitectura limpia", "Avanzado");
        var academia = Academia(curso);
        academia.GetCourseAsync("c-arq", Arg.Any<CancellationToken>()).Returns(new CourseDetail(
            curso, "Lo que se aprende", [], new CourseInstructor("ins", "Tobías Galindo", "Arquitecto", "Bio", null), [],
            [new CoursePricingPlan("contado", "De contado", 390_000m, "COP", 1)]));

        var ficha = Wire(await Controlador(Educacion(academia)).Ficha("educacion", "c-arq", default));

        Assert.Equal("Lo que se aprende", ficha.GetProperty("descripcion").GetString());
        var plan = Assert.Single(ficha.GetProperty("opciones").EnumerateArray());
        Assert.Equal("De contado", plan.GetProperty("titulo").GetString());
        Assert.Equal(404, Estado(await Controlador(Educacion(academia)).Ficha("educacion", "no-existe", default)));
    }

    // ── Alquiler ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Los_equipos_son_los_del_catalogo_con_su_tarifa_por_dia_y_sin_afirmar_disponibilidad()
    {
        var catalogo = Substitute.For<IEquipmentCatalogProvider>();
        var equipos = new[] { Equipo("andamio", "Andamio", "Construcción"), Equipo("taladro", "Taladro", "Herramientas") };
        catalogo.ListAsync(null, Arg.Any<CancellationToken>()).Returns(equipos);

        var elementos = Wire(await Controlador(Alquiler(catalogo)).Listado("alquiler", null, null, null, 50, default))
            .GetProperty("elementos").EnumerateArray().ToList();

        Assert.Equal(equipos.Select(e => e.Id), elementos.Select(e => e.GetProperty("id").GetString()));
        Assert.All(elementos, e =>
        {
            Assert.Equal(45_000m, e.GetProperty("precio").GetProperty("monto").GetDecimal());
            Assert.Equal("dia", e.GetProperty("atributos").GetProperty("periodo").GetString());
            Assert.Equal(JsonValueKind.Null, e.GetProperty("disponibles").ValueKind);
        });
    }

    [Fact]
    public async Task La_ficha_del_equipo_trae_cada_tramo_con_su_precio_por_dia()
    {
        var catalogo = Substitute.For<IEquipmentCatalogProvider>();
        catalogo.GetAsync("andamio", Arg.Any<CancellationToken>()).Returns(Equipo("andamio", "Andamio", "Construcción"));

        var ficha = Wire(await Controlador(Alquiler(catalogo)).Ficha("alquiler", "andamio", default));

        var tramos = ficha.GetProperty("opciones").EnumerateArray().ToList();
        Assert.Equal(new[] { "Desde 1 día", "Desde 7 días" }, tramos.Select(t => t.GetProperty("titulo").GetString()));
        Assert.Equal(38_000m, tramos[1].GetProperty("precio").GetProperty("monto").GetDecimal());
    }

    // ── Booking ──────────────────────────────────────────────────────────────

    /// <summary>
    /// En el orden del árbol, con su categoría; un servicio cuyo precio no es inequívoco («desde…») sale sin precio, no con
    /// un cero.
    /// </summary>
    [Fact]
    public async Task Los_servicios_van_en_el_orden_del_arbol_y_sin_un_precio_que_no_es_inequivoco()
    {
        var fuente = Substitute.For<ICatalogSource<ServicioDeBooking>>();
        fuente.GetAllAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new[]
        {
            Servicio("b", "Masaje terapéutico", "Bienestar", 120_000m, orden: 1),
            Servicio("a", "Asesoría", "Consultoría", null, orden: 0),
        });

        var elementos = Wire(await Controlador(Booking(fuente)).Listado("booking", null, null, null, null, default))
            .GetProperty("elementos").EnumerateArray().ToList();

        Assert.Equal(new[] { "a", "b" }, elementos.Select(e => e.GetProperty("id").GetString()));
        Assert.Equal(JsonValueKind.Null, elementos[0].GetProperty("precio").ValueKind);
        Assert.Equal(120_000m, elementos[1].GetProperty("precio").GetProperty("monto").GetDecimal());
        Assert.Equal("/booking/masaje", elementos[1].GetProperty("atributos").GetProperty("url").GetString());
        Assert.Equal("Bienestar", elementos[1].GetProperty("atributos").GetProperty("categoria").GetString());
    }

    /// <summary>Las tres de la tanda contestan, y la consulta de control no casa nada.</summary>
    [Theory]
    [InlineData("educacion")]
    [InlineData("alquiler")]
    [InlineData("booking")]
    public async Task Contesta_con_su_catalogo_y_la_consulta_de_control_da_cero(string vertical)
    {
        var academia = Academia(Curso("c-arq", "Arquitectura limpia", "Avanzado"));
        var catalogo = Substitute.For<IEquipmentCatalogProvider>();
        catalogo.ListAsync(null, Arg.Any<CancellationToken>()).Returns(new[] { Equipo("andamio", "Andamio", "Construcción") });
        var fuente = Substitute.For<ICatalogSource<ServicioDeBooking>>();
        fuente.GetAllAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new[] { Servicio("a", "Asesoría", null, null, 0) });
        var controlador = new LecturaDelCatalogoController(new[] { Educacion(academia), Alquiler(catalogo), Booking(fuente) })
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var todos = Wire(await controlador.Listado(vertical, null, null, null, null, default));
        var control = Wire(await controlador.Listado(vertical, "xxnoexiste", null, null, null, default));

        Assert.True(todos.GetProperty("total").GetInt32() > 0, $"{vertical}: el listado vino vacío.");
        Assert.Equal(0, control.GetProperty("total").GetInt32());
    }

    private static ILecturaDelCatalogo Educacion(ICourseCatalogProvider academia)
        => CatalogoDeEducacion.Lectura(academia, new CatalogSettings(), Precios());

    private static ILecturaDelCatalogo Alquiler(IEquipmentCatalogProvider catalogo)
        => CatalogoDeAlquiler.Lectura(catalogo, new CatalogSettings(), Precios());

    private static ILecturaDelCatalogo Booking(ICatalogSource<ServicioDeBooking> fuente)
        => CatalogoDeBooking.Lectura(fuente, new CatalogSettings(), Precios());

    private static ICourseCatalogProvider Academia(params CourseSummary[] cursos)
    {
        var academia = Substitute.For<ICourseCatalogProvider>();
        academia.SearchAsync(Arg.Any<CourseQuery>(), Arg.Any<CancellationToken>())
            .Returns(new CourseSearchResult(cursos, cursos.Length));
        return academia;
    }

    private static CourseSummary Curso(string id, string titulo, string nivel) => new(
        Id: id, Title: titulo, Summary: "Un curso", Category: "Tecnología", Level: nivel, InstructorName: "Tobías Galindo",
        CoverImageUrl: null, Price: 390_000m, Currency: "COP", IsFree: false, Rating: 0, LessonCount: 12, DurationMinutes: 240);

    private static RentalEquipment Equipo(string id, string nombre, string categoria) => new(
        Id: id, Name: nombre, Category: categoria, Summary: "Un equipo", Description: "Descripción", CoverUrl: null,
        GalleryUrls: [], Units: 5, DailyRate: 45_000m, Deposit: 200_000m, MinDays: 1, MaxDays: 30, Includes: [], Requirements: [],
        Rates:
        [
            new EquipmentRate("d1", "Desde 1 día", 1, 45_000m, "Tarifa diaria"),
            new EquipmentRate("d7", "Desde 7 días", 7, 38_000m, "Semana o más"),
        ],
        Specs: [], Currency: "COP");

    private static ServicioDeBooking Servicio(string id, string nombre, string? categoria, decimal? precio, int orden) => new(
        Id: id, Nombre: nombre, Categoria: categoria, Detalle: "60 min", Precio: precio, Imagen: null, Imagenes: [],
        Descripcion: "Un servicio", Url: "/booking/masaje", Orden: orden);
}
