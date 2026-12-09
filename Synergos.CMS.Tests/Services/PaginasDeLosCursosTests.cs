using System.Globalization;
using System.Text.Json;
using NSubstitute;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Services.Lecturas;
using Synergos.CMS.Web.Services.Listados;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// Una página por curso (D-001-E1): la lectura de Educación y la grilla de «Cursos» dicen la página de cada curso SÓLO si
/// la tiene; la página pinta lo que dice el catálogo de la academia (el mismo proveedor que la app) y nada inventado; y el
/// precio de la página y el de sus datos estructurados son los que cobra la matrícula.
/// </summary>
/// <remarks>
/// El doble es la FUENTE del contenido, con la forma que sirve el servidor (<c>UmbracoCourseCatalogSource</c>: los planes de
/// <see cref="CoursePricingRules"/>, gratis cuando el precio es 0); el catálogo, la lectura, el formateador y la matrícula
/// son los de verdad.
/// </remarks>
public sealed class PaginasDeLosCursosTests
{
    private const string Git = "dev-git-fundamentals";
    private const string Arquitectura = "dev-clean-architecture";
    private const string Fotos = "foto-producto";

    private static readonly IPriceFormatter Precios = new EsCoPriceFormatter(new CartSettings());

    private sealed class Fuente(params AuthoredCourse[] cursos) : ICatalogSource<AuthoredCourse>
    {
        public Task<IReadOnlyList<AuthoredCourse>> GetAllAsync(string? scope = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<AuthoredCourse>>(cursos);
    }

    private static AuthoredCourse Curso(string id, string titulo, string escuela, decimal precio, string? url, bool? gratis = null)
    {
        var resumen = new CourseSummary(
            Id: id, Title: titulo, Summary: $"Resumen de {titulo}", Category: escuela, Level: "Principiante",
            InstructorName: "Elena Restrepo", CoverImageUrl: $"/media/{id}.jpg", Price: precio, Currency: "COP",
            IsFree: gratis ?? precio <= 0m, Rating: 0d, LessonCount: 2, DurationMinutes: 30, Url: url);
        var leccion = new AuthoredLesson($"{id}-l1", "Tu primer commit", 1, 10, null, "Cuerpo", [], true);
        return new AuthoredCourse(
            new CourseDetail(
                resumen,
                "La descripción larga del curso.",
                ["Hacer commits pequeños."],
                new CourseInstructor("ins-elena", "Elena Restrepo", "Arquitecta de software", "Enseña a ordenar código.", null),
                [],
                CoursePricingRules.Build(precio, "COP")),
            [new AuthoredModule($"{id}-m1", "Primeros pasos", 1, [leccion])]);
    }

    private static CatalogCourseCatalogProvider Catalogo(params AuthoredCourse[] cursos)
        => new(new Fuente(cursos), new InMemoryJsonEntityStore(), new StubContentStream(new StubSocialGraphService(),
            new StubReactionService(), () => new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)));

    private static CatalogCourseCatalogProvider ElCatalogoDeHoy() => Catalogo(
        Curso(Git, "Git desde Cero", "Desarrollo", 0m, "/educacion/git-desde-cero/"),
        Curso(Arquitectura, "Arquitectura Limpia en .NET", "Desarrollo", 89_000m, "/educacion/arquitectura-limpia-en-net/"),
        Curso(Fotos, "Fotografía de producto", "Fotografía", 59_000m, null));

    private static ConsultaDelCatalogo Todo(IReadOnlyDictionary<string, IReadOnlyList<string>>? filtros = null)
        => new(null, filtros ?? new Dictionary<string, IReadOnlyList<string>>(), null, 1, 24);

    [Fact]
    public async Task La_lectura_trae_la_url_del_curso_que_tiene_pagina_y_ninguna_del_que_no()
    {
        var lectura = CatalogoDeEducacion.Lectura(ElCatalogoDeHoy(), new CatalogSettings(), Precios);

        var porId = (await lectura.ListarAsync(Todo())).Elementos.ToDictionary(e => e.Id);

        Assert.Equal("/educacion/git-desde-cero/", porId[Git].Url);
        Assert.Equal("/educacion/arquitectura-limpia-en-net/", porId[Arquitectura].Url);
        Assert.Null(porId[Fotos].Url);
        // Sumando: el curso sin página no trae «url» en el JSON.
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.False(JsonSerializer.SerializeToElement(porId[Fotos], web).TryGetProperty("url", out _));
    }

    [Fact]
    public void Las_tarjetas_de_Cursos_llevan_a_la_pagina_del_curso()
    {
        var peticion = new PeticionDelListado(null, CultureInfo.GetCultureInfo("es-CO"), TimeZoneInfo.Utc, (_, porDefecto) => porDefecto);

        var filas = new CursosDelCatalogo(ElCatalogoDeHoy()).Filas(peticion).ToDictionary(f => f.Id);

        Assert.Equal("/educacion/git-desde-cero/", filas[Git].Href);
        Assert.Equal("/educacion/arquitectura-limpia-en-net/", filas[Arquitectura].Href);
        Assert.Null(filas[Fotos].Href);
    }

    [Theory] // La prueba clave: con el proveedor de verdad, la página, el JSON-LD y la matrícula dicen el mismo precio.
    [InlineData(Arquitectura, 89_000)]
    [InlineData(Git, 0)]
    public async Task El_precio_de_la_pagina_y_el_del_JSON_LD_son_los_que_cobra_la_matricula(string id, int precio)
    {
        var catalogo = ElCatalogoDeHoy();
        var matricula = await new StubEnrollmentService(catalogo, new StubPaymentProvider())
            .EnrollAsync(id, new Student("Ana", "ana@ejemplo.co"), precio > 0 ? "full" : null);

        var curso = await FichaDelCursoEnLaPagina.CursoAsync(catalogo, id);
        var ficha = FichaDelCursoEnLaPagina.Ficha(curso!, Precios);
        using var datos = JsonDocument.Parse(FichaDelCursoEnLaPagina.DatosEstructurados(curso!, "https://synergos.local", "/x/", "Educación", null));
        var oferta = datos.RootElement.GetProperty("offers");

        if (precio > 0)
        {
            Assert.False(matricula.Enrolled);
            Assert.Equal(precio, matricula.Amount);
            Assert.False(ficha.Gratis);
            Assert.Equal(Precios.Format(matricula.Amount, matricula.Currency), ficha.Precio);
            Assert.Equal("$ 89.000", ficha.Precio);
            Assert.Equal(matricula.Amount.ToString(CultureInfo.InvariantCulture), oferta.GetProperty("price").GetString());
            Assert.Equal(matricula.Currency, oferta.GetProperty("priceCurrency").GetString());
        }
        else
        {
            // Gratis declarado por el proveedor: la matrícula entra sin cobro, la página dice «Gratis» y la oferta es 0.
            Assert.True(matricula.Enrolled);
            Assert.Equal(0m, matricula.Amount);
            Assert.True(ficha.Gratis);
            Assert.Null(ficha.Precio);
            Assert.Equal("0", oferta.GetProperty("price").GetString());
            Assert.Equal("COP", oferta.GetProperty("priceCurrency").GetString());
        }
    }

    [Fact] // Un 0 que el proveedor no declara gratis no es un precio ni es «Gratis»: sin oferta, nunca el 0 de un ?? 0.
    public async Task Sin_precio_conocido_no_hay_precio_ni_gratis_ni_oferta()
    {
        var catalogo = Catalogo(Curso("sin-precio", "Curso sin precio", "Datos", 0m, null, gratis: false));

        var curso = await FichaDelCursoEnLaPagina.CursoAsync(catalogo, "sin-precio");
        var ficha = FichaDelCursoEnLaPagina.Ficha(curso!, Precios);
        using var datos = JsonDocument.Parse(FichaDelCursoEnLaPagina.DatosEstructurados(curso!, "https://synergos.local", null, "Educación", null));

        Assert.False(ficha.Gratis);
        Assert.Null(ficha.Precio);
        Assert.False(datos.RootElement.TryGetProperty("offers", out _));
    }

    [Fact]
    public async Task La_ficha_pinta_lo_que_dice_el_catalogo()
    {
        var curso = await FichaDelCursoEnLaPagina.CursoAsync(ElCatalogoDeHoy(), Arquitectura);
        var ficha = FichaDelCursoEnLaPagina.Ficha(curso!, Precios);

        Assert.Equal("Arquitectura Limpia en .NET", ficha.Titulo);
        Assert.Equal("Desarrollo", ficha.Escuela);
        Assert.Equal("Principiante", ficha.Nivel);
        Assert.Equal(1, ficha.Lecciones); // las del temario, que es lo que pinta la app
        Assert.Equal("30 min", ficha.Duracion);
        Assert.Equal(["Hacer commits pequeños."], ficha.Logros);
        Assert.Equal("Primeros pasos", Assert.Single(ficha.Temario).Titulo);
        Assert.True(Assert.Single(ficha.Temario[0].Lecciones).DeMuestra);
        Assert.Equal("Elena Restrepo", ficha.Instructor!.Nombre);
    }

    [Fact]
    public void Los_datos_estructurados_dicen_el_proveedor_del_sitio_y_ninguna_calificacion()
    {
        var curso = Curso(Arquitectura, "Arquitectura </script> Limpia", "Desarrollo", 89_000m, null).Detail;

        var json = FichaDelCursoEnLaPagina.DatosEstructurados(
            curso, "https://synergos.local/", "/educacion/arquitectura/", "Academia Andina", "https://academia.ejemplo");
        using var doc = JsonDocument.Parse(json);
        var raiz = doc.RootElement;

        Assert.Equal("Course", raiz.GetProperty("@type").GetString());
        Assert.Equal("Arquitectura </script> Limpia", raiz.GetProperty("name").GetString());
        Assert.Equal("https://synergos.local/educacion/arquitectura/", raiz.GetProperty("url").GetString());
        Assert.Equal("https://synergos.local/media/dev-clean-architecture.jpg", raiz.GetProperty("image").GetString());
        Assert.Equal("Resumen de Arquitectura Limpia", raiz.GetProperty("description").GetString()); // en texto plano
        Assert.Equal("Academia Andina", raiz.GetProperty("provider").GetProperty("name").GetString());
        Assert.Equal("https://academia.ejemplo", raiz.GetProperty("provider").GetProperty("url").GetString());
        Assert.False(raiz.TryGetProperty("aggregateRating", out _));
        Assert.DoesNotContain("</script>", json, StringComparison.OrdinalIgnoreCase);

        // Sin el nombre del sitio no se declara proveedor: nunca uno escrito.
        using var sinSitio = JsonDocument.Parse(FichaDelCursoEnLaPagina.DatosEstructurados(curso, "https://synergos.local", null, null, null));
        Assert.False(sinSitio.RootElement.TryGetProperty("provider", out _));
    }

    [Theory]
    [InlineData("/educacion/", "dev-git-fundamentals", "/educacion/#/academy/curso/dev-git-fundamentals")]
    [InlineData("/educacion/#/academy", "dev-git-fundamentals", "/educacion/#/academy/curso/dev-git-fundamentals")]
    [InlineData("/educacion/", "con espacio", "/educacion/#/academy/curso/con%20espacio")]
    [InlineData(null, "dev-git-fundamentals", null)]
    [InlineData("#", "dev-git-fundamentals", null)]
    [InlineData("/educacion/", " ", null)]
    public void Inscribirme_lleva_a_la_ficha_de_la_app_en_la_portada(string? portada, string id, string? esperado)
        => Assert.Equal(esperado, FichaDelCursoEnLaPagina.Inscripcion(portada, id));

    [Fact]
    public async Task El_curso_se_lee_por_su_slug_exacto_y_sin_curso_no_hay_ficha()
    {
        var catalogo = ElCatalogoDeHoy();

        Assert.Equal(Git, (await FichaDelCursoEnLaPagina.CursoAsync(catalogo, $" {Git} "))!.Course.Id);
        Assert.Null(await FichaDelCursoEnLaPagina.CursoAsync(catalogo, "no-existe"));
        Assert.Null(await FichaDelCursoEnLaPagina.CursoAsync(catalogo, null));
        Assert.Null(await FichaDelCursoEnLaPagina.CursoAsync(null, Git));
    }

    [Fact] // Un proveedor que responde con OTRO curso, o que falla, no pinta una ficha ajena: la página queda sin ficha.
    public async Task Otro_curso_o_la_lectura_caida_no_pintan_ficha()
    {
        var otro = Substitute.For<ICourseCatalogProvider>();
        otro.GetCourseAsync(Git, Arg.Any<CancellationToken>())
            .Returns(Curso(Arquitectura, "Arquitectura Limpia en .NET", "Desarrollo", 89_000m, null).Detail);
        var caido = Substitute.For<ICourseCatalogProvider>();
        caido.GetCourseAsync(Git, Arg.Any<CancellationToken>()).Returns<CourseDetail?>(_ => throw new HttpRequestException("caído"));

        Assert.Null(await FichaDelCursoEnLaPagina.CursoAsync(otro, Git));
        Assert.Null(await FichaDelCursoEnLaPagina.CursoAsync(caido, Git));
    }

    [Fact] // «Otros cursos de <escuela>»: la lectura filtrada por su escuela; la de un solo curso queda vacía y no se pinta.
    public async Task Otros_cursos_de_la_escuela_salen_de_la_lectura_filtrada_por_su_escuela()
    {
        var lecturas = new[] { CatalogoDeEducacion.Lectura(ElCatalogoDeHoy(), new CatalogSettings(), Precios) };
        Dictionary<string, IReadOnlyList<string>> DeLaEscuela(string escuela) => new() { [FichaDelCursoEnLaPagina.CampoEscuela] = [escuela] };

        var desarrollo = await ListadoDelCatalogoEnLaPagina.LeerAsync(lecturas, CatalogoDeEducacion.Vertical, "nivel", 12, DeLaEscuela("Desarrollo"));
        var fotografia = await ListadoDelCatalogoEnLaPagina.LeerAsync(lecturas, CatalogoDeEducacion.Vertical, "nivel", 12, DeLaEscuela("Fotografía"));

        Assert.Equal([Arquitectura, Git], desarrollo.Select(t => t.Id).Order());
        Assert.Equal("/educacion/git-desde-cero/", desarrollo.Single(t => t.Id == Git).Url);
        Assert.Equal([Fotos], fotografia.Select(t => t.Id));
    }
}
