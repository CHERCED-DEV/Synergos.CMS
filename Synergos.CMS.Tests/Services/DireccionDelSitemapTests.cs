using Synergos.CMS.Web.Services;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// El sitemap codifica cualquier dirección (D-011-R1): las que llevan tilde salían tal cual y quien las seguía recibía un
/// 404; codificadas dan 200.
/// </summary>
public sealed class DireccionDelSitemapTests
{
    private const string Host = "https://booking.example";

    [Theory]
    [InlineData("/booking/consultoria/asesoría-express-30-min/", "https://booking.example/booking/consultoria/asesor%C3%ADa-express-30-min/")]
    [InlineData("/booking/consultoria/consultoría-estratégica-60-min/", "https://booking.example/booking/consultoria/consultor%C3%ADa-estrat%C3%A9gica-60-min/")]
    [InlineData("/tienda/ropa/camiseta-esencial-negra/", "https://booking.example/tienda/ropa/camiseta-esencial-negra/")]
    [InlineData("/", "https://booking.example/")]
    public void Codifica_cada_segmento_de_la_ruta(string ruta, string esperada)
    {
        Assert.Equal(esperada, DireccionDelSitemap.Loc(Host, ruta));
    }

    [Fact]
    public void Lo_que_ya_venia_codificado_no_se_codifica_dos_veces_y_la_consulta_queda_igual()
    {
        Assert.Equal(
            "https://booking.example/booking/asesor%C3%ADa/?p=1&q=a",
            DireccionDelSitemap.Loc(Host, "/booking/asesor%C3%ADa/?p=1&q=a"));
    }

    [Fact]
    public void Los_dos_sitemaps_escriben_la_direccion_con_la_misma_regla()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }

        foreach (var controlador in new[] { "SitemapController.cs", "NewsSitemapController.cs" })
        {
            var texto = File.ReadAllText(Path.Combine(dir!.FullName, "Synergos.CMS.Web", "Controllers", controlador));
            Assert.Contains("DireccionDelSitemap.Loc(", texto, StringComparison.Ordinal);
        }
    }
}
