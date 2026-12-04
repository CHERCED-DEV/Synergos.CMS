using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Services.Lecturas;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// Viajes con páginas (006, vuelta 3): la lectura de las estadías dice la página de cada una SÓLO si la tiene (D2 = A,
/// sumando), el Listado filtra por lo que escribió el editor y lleva a esa página, y la página de la estadía declara sus
/// datos estructurados sólo con lo que la estadía dice de sí.
/// </summary>
public sealed class PaginasDeLasEstadiasTests
{
    private sealed class Fuente(params StayDetail[] estadias) : ICatalogSource<StayDetail>
    {
        public Task<IReadOnlyList<StayDetail>> GetAllAsync(string? scope = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<StayDetail>>(estadias);
    }

    private static StayDetail Estadia(string id, string nombre, string ciudad, string region, string? url = null, params string[] fotos)
        => new(id, nombre, ciudad, region, string.Empty, string.Empty, fotos, [], [], new StayGeo(0, 0),
            new StayReviewSummary(9.4, 120, "Limpio", []), ["STD"], url);

    private static ILecturaDelCatalogo Lectura(params StayDetail[] estadias)
        => CatalogoDeEstadias.Lectura(new Fuente(estadias), new CatalogSettings());

    private static ConsultaDelCatalogo Todo(IReadOnlyDictionary<string, IReadOnlyList<string>>? filtros = null)
        => new(null, filtros ?? new Dictionary<string, IReadOnlyList<string>>(), null, 1, 24);

    [Fact]
    public async Task La_lectura_trae_la_url_de_la_estadia_que_tiene_pagina_y_ninguna_de_la_que_no()
    {
        var listado = await Lectura(
            Estadia("ctg-getsemani", "Casa Getsemaní", "Cartagena", "Bolívar", "/viajes/casa-getsemani-boutique/"),
            Estadia("eje-salento", "Finca Niebla Alta", "Salento", "Quindío")).ListarAsync(Todo());

        var porId = listado.Elementos.ToDictionary(e => e.Id);
        Assert.Equal("/viajes/casa-getsemani-boutique/", porId["ctg-getsemani"].Url);
        Assert.Null(porId["eje-salento"].Url);

        // Sumando: en el JSON, el elemento sin página no trae «url» (ninguna vertical cambia si no la tiene).
        var opciones = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.False(JsonSerializer.SerializeToElement(porId["eje-salento"], opciones).TryGetProperty("url", out _));
        Assert.Equal("/viajes/casa-getsemani-boutique/",
            JsonSerializer.SerializeToElement(porId["ctg-getsemani"], opciones).GetProperty("url").GetString());
    }

    [Fact]
    public async Task El_listado_filtra_por_lo_que_escribio_el_editor_y_la_tarjeta_lleva_a_la_pagina()
    {
        var lecturas = new[]
        {
            Lectura(
                Estadia("ctg-getsemani", "Casa Getsemaní", "Cartagena", "Bolívar", "/viajes/casa-getsemani-boutique/"),
                Estadia("eje-salento", "Finca Niebla Alta", "Salento", "Quindío", "/viajes/finca-niebla-alta/"),
                Estadia("eje-filandia", "Hacienda Café & Bruma", "Filandia", "Quindío")),
        };

        var eje = await ListadoDelCatalogoEnLaPagina.LeerAsync(
            lecturas, "viajes", "region", 12, ListadoDelCatalogoEnLaPagina.Filtros(" ciudad = Salento , Filandia "));
        var todas = await ListadoDelCatalogoEnLaPagina.LeerAsync(lecturas, "viajes", "region", 12, ListadoDelCatalogoEnLaPagina.Filtros(""));

        Assert.Equal(["eje-filandia", "eje-salento"], eje.Select(t => t.Id).Order());
        Assert.Equal("/viajes/finca-niebla-alta/", eje.Single(t => t.Id == "eje-salento").Url);
        Assert.Null(eje.Single(t => t.Id == "eje-filandia").Url);
        Assert.Equal(3, todas.Count);
    }

    [Theory] // sin la forma campo=valor, no filtra: el listado sale entero
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Cartagena")]
    [InlineData("=Cartagena")]
    [InlineData("ciudad=")]
    public void Un_filtro_sin_forma_no_filtra(string? escrito)
        => Assert.Empty(ListadoDelCatalogoEnLaPagina.Filtros(escrito));

    [Fact]
    public void Los_datos_estructurados_dicen_solo_lo_que_la_estadia_dice_de_si()
    {
        var estadia = Estadia("ctg-getsemani", "Casa Getsemaní </script>", "Cartagena", "Bolívar", null,
            "/media/a/getsemani.jpg", "https://cdn.ejemplo/b.jpg");

        var json = FichaDeLaEstadiaEnLaPagina.DatosEstructurados(estadia, "https://synergos.local/", "/viajes/casa-getsemani-boutique/");
        using var doc = JsonDocument.Parse(json);
        var raiz = doc.RootElement;

        Assert.Equal("LodgingBusiness", raiz.GetProperty("@type").GetString());
        Assert.Equal("Casa Getsemaní </script>", raiz.GetProperty("name").GetString());
        Assert.Equal("https://synergos.local/viajes/casa-getsemani-boutique/", raiz.GetProperty("url").GetString());
        Assert.Equal(["https://synergos.local/media/a/getsemani.jpg", "https://cdn.ejemplo/b.jpg"],
            raiz.GetProperty("image").EnumerateArray().Select(i => i.GetString()));
        Assert.Equal("Cartagena", raiz.GetProperty("address").GetProperty("addressLocality").GetString());
        Assert.Equal("Bolívar", raiz.GetProperty("address").GetProperty("addressRegion").GetString());
        // Aunque la estadía traiga opiniones, ni calificación ni precios: sólo lo que la estadía dice de sí.
        Assert.Equal(["@context", "@type", "name", "url", "image", "address"], raiz.EnumerateObject().Select(p => p.Name));
        // Y el JSON no puede cerrar el <script> en que va.
        Assert.DoesNotContain("</script>", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // El «Filtro» del Listado: lo que el esquema deja escribir es lo que la vista lee y la página entiende
    public void El_filtro_que_el_esquema_admite_es_el_que_la_vista_lee_y_entiende()
    {
        var web = Path.Combine(RaizDelRepo(), "Synergos.CMS.Web");
        var propiedad = XDocument.Load(Path.Combine(web, "uSync", "v9", "ContentTypes", "elementcompcataloglist.config"))
            .Descendants("GenericProperty")
            .Single(p => (string?)p.Element("Alias") == "catalogFilter");
        var admite = new Regex((string)propiedad.Element("Validation")!);
        var ejemplos = Regex.Matches((string)propiedad.Element("Description")!, @"\b[a-z]+=[^\s.]+").Select(m => m.Value).ToList();

        Assert.Equal("Umbraco.TextBox", (string?)propiedad.Element("Type"));
        Assert.Equal("false", (string?)propiedad.Element("Mandatory"));
        Assert.Equal(["ciudad=Cartagena", "ciudad=Salento,Filandia"], ejemplos);
        Assert.All(ejemplos, e =>
        {
            Assert.Matches(admite, e);
            Assert.NotEmpty(ListadoDelCatalogoEnLaPagina.Filtros(e)[CatalogoDeEstadias.CampoCiudad]);
        });
        Assert.Matches(admite, string.Empty);
        Assert.DoesNotMatch(admite, "Cartagena");
        Assert.Contains("ListadoDelCatalogoEnLaPagina.Filtros(Model.Value<string>(\"catalogFilter\"))",
            File.ReadAllText(Path.Combine(web, "Views", "Partials", "Elements", "Comp", "CatalogList.cshtml")));
    }

    private static string RaizDelRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
