using System.Reflection;
using System.Xml.Linq;
using NSubstitute;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Web.Common.Controllers;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// El sitemap lista sólo páginas (D-016-Q7b): un nodo con plantilla entra; uno sin plantilla (configuración, o un dato
/// que pinta una app) no, porque su URL da 404. Salvo el tipo cuya página pinta un controlador (D-001-E1): las
/// estadías y los cursos dan 200 sin plantilla, y el tipo se declara en UN sitio (<see cref="PaginasDeUnControlador"/>).
/// </summary>
public sealed class SitemapDePaginasTests
{
    [Theory]
    [InlineData(1052, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(null, false)]
    public void Con_plantilla_entra_sin_plantilla_no(int? plantilla, bool entra)
    {
        Assert.Equal(entra, SitemapController.EsPagina(plantilla));
    }

    [Theory]
    [InlineData("stayListing", null, true)]
    [InlineData("coursePage", 0, true)]
    [InlineData("coursePage", 1052, true)]
    [InlineData("stayRoom", null, true)]
    [InlineData("eventPage", null, false)]
    [InlineData("siteConfigFolder", null, false)]
    [InlineData("pageBase", 1052, true)]
    public void El_tipo_que_pinta_un_controlador_es_pagina_aunque_no_tenga_plantilla(string tipo, int? plantilla, bool esPagina)
        => Assert.Equal(esPagina, SitemapController.EsPagina(Nodo(tipo, plantilla)));

    [Theory] // El menú NO cambia: una estadía o un curso no se cuelan en la cabecera ni en el pie.
    [InlineData("stayListing")]
    [InlineData("coursePage")]
    [InlineData("stayRoom")]
    public void El_menu_sigue_con_la_plantilla(string tipo)
        => Assert.False(NavegacionDelSitio.EsPagina(Nodo(tipo, null)));

    [Fact] // La declaración, en las dos direcciones: ni un controlador sin declarar ni un declarado sin controlador.
    public void Todo_controlador_de_un_tipo_sin_plantilla_esta_declarado_y_cada_declarado_tiene_su_controlador()
    {
        var web = Path.Combine(RaizDelRepo(), "Synergos.CMS.Web");
        var plantillas = Directory.EnumerateFiles(Path.Combine(web, "uSync", "v9", "ContentTypes"), "*.config")
            .Select(f => XDocument.Load(f).Root!)
            .Where(r => r.Name.LocalName == "ContentType" && r.Attribute("Alias") is not null)
            .GroupBy(r => (string)r.Attribute("Alias")!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => ((string?)g.First().Element("Info")?.Element("DefaultTemplate"))?.Trim() ?? string.Empty,
                StringComparer.OrdinalIgnoreCase);

        var controladores = typeof(SitemapController).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && typeof(RenderController).IsAssignableFrom(t))
            .ToList();
        var sinPlantilla = controladores
            .Select(c => (Controlador: c, Tipo: c.Name[..^"Controller".Length]))
            .Where(x => plantillas.TryGetValue(x.Tipo, out var plantilla) && plantilla.Length == 0)
            .ToList();

        // Todo controlador de un tipo sin plantilla está declarado, con su tipo.
        Assert.Equal(
            sinPlantilla.Select(x => x.Controlador.FullName).Order(),
            PaginasDeUnControlador.Tipos.Values.Select(t => t.FullName).Order());
        Assert.All(sinPlantilla, x => Assert.Same(
            x.Controlador,
            PaginasDeUnControlador.Tipos.Single(d => string.Equals(d.Key, x.Tipo, StringComparison.OrdinalIgnoreCase)).Value));

        // Y cada declarado: un tipo que existe sin plantilla, su controlador por la convención de Umbraco, y su vista.
        Assert.Equal(["coursePage", "stayListing", "stayRoom"], PaginasDeUnControlador.Tipos.Keys.Order(StringComparer.Ordinal));
        Assert.All(PaginasDeUnControlador.Tipos, d =>
        {
            Assert.Equal(string.Empty, plantillas[d.Key]);
            Assert.Contains(d.Value, controladores);
            Assert.Equal(d.Key + "Controller", d.Value.Name, ignoreCase: true);
            var vista = (string)d.Value.GetField("Vista", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
            Assert.True(File.Exists(Path.Combine(web, vista.TrimStart('~', '/'))), vista);
        });
    }

    private static IPublishedContent Nodo(string tipo, int? plantilla)
    {
        var nodo = Substitute.For<IPublishedContent>();
        var contentType = Substitute.For<IPublishedContentType>();
        contentType.Alias.Returns(tipo);
        nodo.ContentType.Returns(contentType);
        nodo.TemplateId.Returns(plantilla);
        return nodo;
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
