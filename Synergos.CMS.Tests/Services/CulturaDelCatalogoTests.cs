using System.Globalization;
using NSubstitute;
using Synergos.CMS.Web.Services.Catalog;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Web;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// El idioma de las etiquetas de un catálogo del contenido (D-VERT-2.1, D-VERT-2.3): las fichas se piden a la API, que no
/// es una página, y el diccionario contestaba en la cultura del servidor («Rooms», «Submit the application») a un sitio
/// en es-CO.
/// </summary>
public sealed class CulturaDelCatalogoTests : IDisposable
{
    private readonly CultureInfo _antes = CultureInfo.CurrentUICulture;

    // La cultura de la petición, en inglés como la del servidor: si la del sitio se ignorara, la prueba lo vería.
    public CulturaDelCatalogoTests() => CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentUICulture = _antes;

    [Fact]
    public void Sin_pagina_las_etiquetas_salen_en_la_cultura_del_sitio()
    {
        var sinContexto = Substitute.For<IUmbracoContextAccessor>();

        var cultura = CulturaDelCatalogo.De(sinContexto, Sitio("es-co"));

        Assert.Equal("es-CO", cultura.Name);
    }

    [Fact]
    public void Un_sitio_sin_cultura_cae_a_la_de_la_peticion()
    {
        var sinContexto = Substitute.For<IUmbracoContextAccessor>();

        var cultura = CulturaDelCatalogo.De(sinContexto, Sitio());

        Assert.Equal("en-US", cultura.Name);
    }

    [Theory]
    [InlineData("UmbracoStayContentSource.cs", "CulturaDelCatalogo.De(_umbracoContextAccessor, sitio)")]
    [InlineData("UmbracoTramiteCatalogSource.cs", "CulturaDelCatalogo.De(_umbracoContextAccessor, portal)")]
    public void Las_fuentes_piden_el_diccionario_en_esa_cultura(string fichero, string llamada)
    {
        var fuente = File.ReadAllText(Path.Combine(Raiz(), "Synergos.CMS.Web", "Services", "Catalog", fichero));

        Assert.DoesNotContain("CreateDictionary()", fuente, StringComparison.Ordinal);
        Assert.Contains("CreateDictionary(cultura)", fuente, StringComparison.Ordinal);
        Assert.Contains(llamada, fuente, StringComparison.Ordinal);
    }

    private static IPublishedContent Sitio(params string[] culturas)
    {
        var sitio = Substitute.For<IPublishedContent>();
        sitio.Cultures.Returns(culturas.ToDictionary(
            c => c,
            c => new PublishedCultureInfo(c, "Viajes", "viajes", DateTime.UnixEpoch)));
        return sitio;
    }

    private static string Raiz()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }
        return dir!.FullName;
    }
}
