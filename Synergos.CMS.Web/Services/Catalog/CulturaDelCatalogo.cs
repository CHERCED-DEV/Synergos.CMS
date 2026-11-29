using System.Globalization;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Web;

namespace Synergos.CMS.Web.Services.Catalog;

/// <summary>
/// En qué idioma escribe un catálogo del contenido las etiquetas que salen del Dictionary: el de la página si Umbraco
/// enrutó una; si no, el del sitio del catálogo; y si el sitio no tiene cultura, el de la petición.
/// </summary>
/// <remarks>
/// Las apps piden sus fichas a la API (<c>/api/gov</c>, <c>/api/travel</c>), que no es una página: la cultura de esa
/// petición es la del servidor, y el diccionario contestaba en inglés («Submit the application», «Rooms») a un sitio en
/// es-CO (D-VERT-2.1, D-VERT-2.3). Cuando hay página, sigue a su idioma, como antes (#134).
/// </remarks>
internal static class CulturaDelCatalogo
{
    public static CultureInfo De(IUmbracoContextAccessor contexto, IPublishedContent sitio)
    {
        var deLaPagina = contexto.TryGetUmbracoContext(out var umbraco) ? umbraco.PublishedRequest?.Culture : null;
        var cultura = !string.IsNullOrWhiteSpace(deLaPagina) ? deLaPagina : sitio.Cultures.Keys.FirstOrDefault();
        return string.IsNullOrWhiteSpace(cultura) ? CultureInfo.CurrentUICulture : CultureInfo.GetCultureInfo(cultura);
    }
}
