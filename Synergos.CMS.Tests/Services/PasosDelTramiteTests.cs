using System.Text.RegularExpressions;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// Los tres pasos de un trámite del CMS (D-VERT-2.1): salían en inglés («Submit the application»), porque la fuente
/// pedía el diccionario en la cultura de la petición y <c>/api/gov</c> no es una página. Y el tercero decía otra cosa que
/// la semilla.
/// </summary>
public sealed partial class PasosDelTramiteTests
{
    private static string Raiz()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }
        return dir!.FullName;
    }

    private static string Fuente()
        => File.ReadAllText(Path.Combine(Raiz(), "Synergos.CMS.Web", "Services", "Catalog", "UmbracoTramiteCatalogSource.cs"));

    [Fact]
    public void La_fuente_pide_el_diccionario_en_la_cultura_del_portal_y_no_en_la_de_la_peticion()
    {
        var fuente = Fuente();

        Assert.DoesNotContain("CreateDictionary()", fuente, StringComparison.Ordinal);
        Assert.Contains("CreateDictionary(cultura)", fuente, StringComparison.Ordinal);
        Assert.Contains("CulturaDelCatalogo.De(_umbracoContextAccessor, portal)", fuente, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("gov.step.submit.title.config", "Gov.Step.Submit.Title")]
    [InlineData("gov.step.submit.detail.config", "Gov.Step.Submit.Detail")]
    [InlineData("gov.step.review.title.config", "Gov.Step.Review.Title")]
    [InlineData("gov.step.review.detail.config", "Gov.Step.Review.Detail")]
    [InlineData("gov.step.resolution.title.config", "Gov.Step.Resolution.Title")]
    [InlineData("gov.step.resolution.detail.config", "Gov.Step.Resolution.Detail")]
    public void El_texto_del_diccionario_en_es_CO_es_el_respaldo_del_codigo(string fichero, string clave)
    {
        var diccionario = File.ReadAllText(Path.Combine(Raiz(), "Synergos.CMS.Web", "uSync", "v9", "Dictionary", fichero));
        var enEspanol = Traduccion().Match(diccionario).Groups[1].Value;

        var respaldo = Regex.Match(Fuente(), $"\"{Regex.Escape(clave)}\",\\s*\"([^\"]*)\"").Groups[1].Value;

        Assert.False(string.IsNullOrEmpty(enEspanol));
        Assert.Equal(enEspanol, respaldo);
    }

    [GeneratedRegex("<Translation Language=\"es-CO\">([^<]*)</Translation>")]
    private static partial Regex Traduccion();
}
