using Umbraco.Cms.Core.Models.PublishedContent;

namespace Synergos.CMS.Web.Services;

/// <summary>
/// «Ocultar de búsqueda» (<c>hideFromSearch</c>, de <c>compNavigation</c>) saca la página de TODA búsqueda (D-SEO-1):
/// del buscador del sitio (<see cref="ExamineSearchProvider"/>), del sitemap
/// (<see cref="Controllers.SitemapController"/>) y de los motores, con <c>noindex,follow</c> en el head
/// (<c>_SeoHead.cshtml</c>). Una sola regla para los tres sitios.
/// </summary>
/// <remarks>
/// Medido en la real antes: la agenda del personal de Booking y «Mi reserva» de Hoteles llevaban la marca, y aun así
/// salían en <c>/api/search</c>, en <c>/sitemap.xml</c> y con <c>index,follow</c>: nada leía la marca.
/// <c>follow</c> y no <c>nofollow</c>: la página no se lista, pero sus enlaces siguen llevando a páginas que sí.
/// </remarks>
public static class OcultaDeLaBusqueda
{
    public const string Alias = "hideFromSearch";

    public const string RobotsOculta = "noindex,follow";

    public const string RobotsPorDefecto = "index,follow";

    /// <summary>Si el nodo lleva «Ocultar de búsqueda». Un nodo sin la propiedad no está oculto.</summary>
    public static bool Es(IPublishedContent? nodo, IPublishedValueFallback fallback)
        => nodo is not null && nodo.Value<bool>(fallback, Alias);

    /// <summary>
    /// El <c>robots</c> del head: <c>noindex,follow</c> si está oculta, sin importar lo que diga <c>metaRobots</c>
    /// (la marca saca de TODA búsqueda); si no, lo declarado, o <c>index,follow</c>.
    /// </summary>
    public static string Robots(bool oculta, string? declarado)
        => oculta ? RobotsOculta : string.IsNullOrWhiteSpace(declarado) ? RobotsPorDefecto : declarado;
}
