using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Web;

namespace Synergos.CMS.Web.Services.Reservas;

/// <summary>
/// Las fichas que pueden reservarse en el sitio de una página (011-booking-reserva, D-011-R1): las que llevan la composición
/// «reservable», bajo el <c>siteRoot</c> de esa página.
/// </summary>
/// <remarks>
/// <para><b>Para qué</b>: el bloque de la reserva en una página que no es una ficha —«Reservar»— ofrece los servicios del
/// sitio y quien reserva elige uno. Cuáles se ofrecen —marcados y completos— lo decide quien lee la ficha (el resolutor),
/// con la MISMA regla que la oferta: esto sólo los encuentra.</para>
///
/// <para><b>Sólo su sitio</b>: el <c>siteRoot</c> de la página, nunca la raíz del árbol (que sería el hub y juntaría los
/// servicios de todos los sitios). Sin <c>siteRoot</c>, ninguno.</para>
/// </remarks>
public interface IFichasReservablesDelSitio
{
    /// <summary>Las fichas con la composición «reservable» del sitio de <paramref name="pagina"/>, en el orden del árbol.</summary>
    IReadOnlyList<IPublishedContent> De(IPublishedContent pagina);

    /// <summary>Las del sitio de la página de la petición (D-011-R3, la agenda del día); sin petición, ninguna.</summary>
    IReadOnlyList<IPublishedContent> DeLaPeticion();
}

/// <summary>El recorrido de la caché publicada (como los catálogos), acotado al sitio de la página.</summary>
public sealed class FichasReservablesDelSitio : IFichasReservablesDelSitio
{
    /// <summary>El tipo de la raíz de un sitio.</summary>
    public const string RaizDelSitio = "siteRoot";

    /// <summary>Cuántas se miran como mucho: un catálogo de servicios, no la tienda.</summary>
    public const int Tope = 50;

    private readonly IVariationContextAccessor _variacion;
    private readonly IUmbracoContextAccessor? _contexto;

    public FichasReservablesDelSitio(IVariationContextAccessor variacion, IUmbracoContextAccessor? contexto = null)
    {
        _variacion = variacion;
        _contexto = contexto;
    }

    public IReadOnlyList<IPublishedContent> DeLaPeticion()
        => _contexto is not null && _contexto.TryGetUmbracoContext(out var c) && c.PublishedRequest?.PublishedContent is { } pagina
            ? De(pagina)
            : [];

    public IReadOnlyList<IPublishedContent> De(IPublishedContent pagina)
    {
        ArgumentNullException.ThrowIfNull(pagina);
        var raiz = pagina.AncestorOrSelf(RaizDelSitio);
        return raiz is null
            ? []
            : raiz.Descendants(_variacion).Where(c => c.HasProperty(FichaReservable.Marca)).Take(Tope).ToList();
    }
}
