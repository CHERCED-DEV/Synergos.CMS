using System.Globalization;
using Synergos.CMS.Web.Services;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// El idioma y los landmarks de las páginas públicas (D-016-Z7, Z8): <c>lang="es-CO"</c> y no <c>es</c>; un solo
/// <c>main</c> por página, enfocable para el enlace que salta a él; y la raíz con su enlace para saltar, su main y su pie.
/// </summary>
public sealed class IdiomaYLandmarksTests
{
    [Fact]
    public void El_idioma_del_documento_lleva_la_region()
    {
        Assert.Equal("es-CO", IdiomaDelDocumento.De(new CultureInfo("es-CO")));
        Assert.Equal("es", IdiomaDelDocumento.De(new CultureInfo("es")));
        Assert.Equal("iv", IdiomaDelDocumento.De(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("_Layout.cshtml")]
    [InlineData("PageBare.cshtml")]
    [InlineData("PlatformRoot.cshtml")]
    public void Las_paginas_publicas_declaran_la_cultura_con_su_region(string vista)
    {
        var texto = Vista(vista);

        Assert.Contains("IdiomaDelDocumento.De(", texto, StringComparison.Ordinal);
        Assert.DoesNotContain("TwoLetterISOLanguageName", texto, StringComparison.Ordinal);
    }

    [Fact]
    public void Las_vistas_con_la_cultura_del_sitio_tambien_declaran_su_region()
    {
        // Account, Admin y Error se pintan en la cultura de su sitio ([CulturaDelSitio]), así que su lang es la del
        // sitio con su región, como las públicas (corrección de D-016-Z7).
        var vistas = Path.Combine(RepoRoot(), "Synergos.CMS.Web", "Views");
        var ficheros = Directory.GetFiles(Path.Combine(vistas, "Account"), "*.cshtml")
            .Concat(Directory.GetFiles(Path.Combine(vistas, "Admin"), "*.cshtml"))
            .Append(Path.Combine(vistas, "Error.cshtml"))
            .Where(f => File.ReadAllText(f).Contains("<html lang=", StringComparison.Ordinal))
            .ToList();

        Assert.True(ficheros.Count >= 22, $"Se esperaban al menos 22 vistas con <html>; hay {ficheros.Count}.");
        Assert.All(ficheros, f =>
        {
            var texto = File.ReadAllText(f);
            Assert.Contains("IdiomaDelDocumento.De(", texto, StringComparison.Ordinal);
            Assert.DoesNotContain("TwoLetterISOLanguageName", texto, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void El_main_de_la_pagina_recibe_el_foco_del_enlace_para_saltar()
    {
        Assert.Contains("<main id=\"main-content\" tabindex=\"-1\"", Vista("_Layout.cshtml"), StringComparison.Ordinal);
    }

    [Fact]
    public void La_raiz_tiene_enlace_para_saltar_main_y_pie()
    {
        var raiz = Vista("PlatformRoot.cshtml");

        Assert.Contains("<a class=\"syn-skip-link\" href=\"#main-content\">", raiz, StringComparison.Ordinal);
        Assert.Contains("<main id=\"main-content\" tabindex=\"-1\"", raiz, StringComparison.Ordinal);
        Assert.Contains("<footer class=\"syn-launcher__footer\">", raiz, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("elementLayout2ColMainSidebar.cshtml")]
    [InlineData("elementLayoutHolyGrail.cshtml")]
    [InlineData("elementLayoutSidebarMain.cshtml")]
    public void Un_layout_del_block_grid_no_abre_un_segundo_main(string vista)
    {
        var texto = File.ReadAllText(Path.Combine(RepoRoot(), "Synergos.CMS.Web", "Views", "Partials", "blockgrid", "Components", vista));

        Assert.DoesNotContain("<main", texto.Replace("<main>", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    private static string Vista(string nombre)
        => File.ReadAllText(Path.Combine(RepoRoot(), "Synergos.CMS.Web", "Views", nombre));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }
        return dir!.FullName;
    }
}
