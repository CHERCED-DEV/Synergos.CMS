using Synergos.CMS.Web.Services;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// La página no encontrada sale con el sitio de la ruta pedida (D-016-Z2): sin dominios, el primer segmento.
/// </summary>
public sealed class PaginaNoEncontradaTests
{
    private static readonly (string Url, string Sitio)[] Sitios =
        [("/tienda/", "Tienda"), ("/educacion/", "Educación"), ("/synergos/", "SynergosLabs")];

    [Theory]
    [InlineData("/tienda/no-existe/", "Tienda")]
    [InlineData("/TIENDA/ropa/no-esta/", "Tienda")]
    [InlineData("/educacion", "Educación")]
    [InlineData("/synergos/apps/nada/", "SynergosLabs")]
    public void El_sitio_es_el_del_primer_segmento(string ruta, string esperado) =>
        Assert.Equal(esperado, PaginaNoEncontrada.SitioDeLaRuta(ruta, Sitios));

    [Theory]
    [InlineData("/no-es-un-sitio/")]
    [InlineData("/")]
    [InlineData(null)]
    public void Sin_sitio_que_case_cae_a_la_plataforma(string? ruta) =>
        Assert.Null(PaginaNoEncontrada.SitioDeLaRuta(ruta, Sitios));
}
