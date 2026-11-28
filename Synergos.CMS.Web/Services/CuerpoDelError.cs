using Microsoft.AspNetCore.Html;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Strings;

namespace Synergos.CMS.Web.Services;

/// <summary>
/// El cuerpo de una <c>transversalErrorPage</c> (D-016-Z2b). El RTE de Umbraco 13 da un <see cref="IHtmlEncodedString"/>,
/// no un <see cref="IHtmlContent"/>: leído como <c>IHtmlContent</c> llegaba null, y /error/404 pintaba el título sin el
/// texto. Se acepta cualquiera de las dos formas y el texto plano.
/// </summary>
public static class CuerpoDelError
{
    public const string Alias = "errorBody";

    public static IHtmlContent? De(IPublishedElement? pagina, IPublishedValueFallback fallback)
    {
        var html = pagina?.Value<object>(fallback, Alias) switch
        {
            IHtmlEncodedString codificado => codificado.ToHtmlString(),
            IHtmlContent contenido => (contenido as HtmlString)?.Value ?? Escribir(contenido),
            string texto => texto,
            _ => null,
        };
        return string.IsNullOrWhiteSpace(html) ? null : new HtmlString(html);
    }

    private static string Escribir(IHtmlContent contenido)
    {
        using var escritor = new StringWriter();
        contenido.WriteTo(escritor, System.Text.Encodings.Web.HtmlEncoder.Default);
        return escritor.ToString();
    }
}
