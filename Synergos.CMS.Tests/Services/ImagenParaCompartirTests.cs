using Synergos.CMS.Web.Services;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// La imagen para compartir (D-016-X1): se pide a ImageSharp en 1200 × 630 recortada, conserve o no la URL su consulta,
/// y la imagen propia de un producto, un equipo o un inmueble va antes que la de los bloques.
/// </summary>
public sealed class ImagenParaCompartirTests
{
    [Theory]
    [InlineData("https://sitio/media/a/foto.jpg", "https://sitio/media/a/foto.jpg?width=1200&height=630&rmode=crop")]
    [InlineData("https://sitio/media/a/foto.jpg?v=2", "https://sitio/media/a/foto.jpg?v=2&width=1200&height=630&rmode=crop")]
    public void Se_pide_en_el_tamano_de_las_redes(string url, string esperada)
    {
        Assert.Equal(esperada, ImagenParaCompartir.ParaCompartir(url));
    }

    [Fact]
    public void La_imagen_propia_va_primero_y_la_del_producto_antes_que_ninguna()
    {
        Assert.Equal("productImages", ImagenParaCompartir.PropiedadesPropias[0]);
        Assert.Contains("equipmentCover", ImagenParaCompartir.PropiedadesPropias);
    }

    // El orden por AUSENCIA (016, lo que vio 006): la de la página, la de la marca, la del sitio. La de la marca es el
    // respaldo de las páginas sin imagen, no la que tapa la propia.
    [Theory]
    [InlineData("pagina", "marca", "sitio", "pagina")]
    [InlineData("pagina", null, "sitio", "pagina")]
    [InlineData(null, "marca", "sitio", "marca")]
    [InlineData("", "marca", "sitio", "marca")]
    [InlineData("  ", "marca", "sitio", "marca")]
    [InlineData(null, null, "sitio", "sitio")]
    [InlineData(null, "", "sitio", "sitio")]
    [InlineData(null, null, null, null)]
    public void La_de_la_pagina_va_antes_que_la_de_la_marca_y_esta_antes_que_la_del_sitio(
        string? pagina, string? marca, string? sitio, string? esperada)
    {
        Assert.Equal(esperada, ImagenParaCompartir.Resolver(() => pagina, () => marca, () => sitio));
    }

    [Fact]
    public void Sin_marca_es_la_de_la_pagina_y_luego_la_del_sitio()
    {
        Assert.Equal("sitio", ImagenParaCompartir.Resolver(() => null, deLaMarca: null, () => "sitio"));
    }

    [Fact]
    public void Cada_una_se_pide_solo_si_la_anterior_falto()
    {
        var pedidas = new List<string>();
        string? Pide(string cual, string? url) { pedidas.Add(cual); return url; }

        ImagenParaCompartir.Resolver(() => Pide("pagina", "p"), () => Pide("marca", "m"), () => Pide("sitio", "s"));
        Assert.Equal(["pagina"], pedidas);

        pedidas.Clear();
        ImagenParaCompartir.Resolver(() => Pide("pagina", null), () => Pide("marca", "m"), () => Pide("sitio", "s"));
        Assert.Equal(["pagina", "marca"], pedidas);
    }

    [Fact]
    public void La_cabecera_ya_no_pone_la_de_la_marca_antes_que_la_de_la_pagina()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }

        var vista = File.ReadAllText(Path.Combine(dir!.FullName, "Synergos.CMS.Web", "Views", "Shared", "_SeoHead.cshtml"));

        Assert.DoesNotContain("?? siteConfig?.Value<IPublishedContent>(\"socialOgImage\")", vista, StringComparison.Ordinal);
        Assert.Matches(
            new System.Text.RegularExpressions.Regex(
                @"ImagenParaCompartir\.DeLaPagina\(\s*page,\s*\(\)\s*=>\s*siteConfig\?\.Value<IPublishedContent>\(""socialOgImage""\)"),
            vista);
    }
}
