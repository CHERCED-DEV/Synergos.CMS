using Synergos.CMS.Tests.Services.SynHost;
using Synergos.CMS.Web.Services;
using Umbraco.Cms.Core.Strings;

namespace Synergos.CMS.Tests.Services;

/// <summary>El cuerpo de la página de error se pinta aunque el RTE lo dé como IHtmlEncodedString (D-016-Z2b).</summary>
public sealed class CuerpoDelErrorTests
{
    [Fact]
    public void El_cuerpo_del_RTE_llega_aunque_venga_como_IHtmlEncodedString()
    {
        var pagina = ElementoFalso.Con((CuerpoDelError.Alias, new HtmlEncodedString("<p>La dirección que buscas no existe.</p>")));

        var cuerpo = CuerpoDelError.De(pagina, ElementoFalso.Fallback);

        Assert.NotNull(cuerpo);
        Assert.Equal("<p>La dirección que buscas no existe.</p>", ((Microsoft.AspNetCore.Html.HtmlString)cuerpo!).Value);
    }

    [Fact]
    public void Sin_cuerpo_no_hay_bloque() =>
        Assert.Null(CuerpoDelError.De(ElementoFalso.Con(("errorTitle", "No encontramos esta página")), ElementoFalso.Fallback));
}
