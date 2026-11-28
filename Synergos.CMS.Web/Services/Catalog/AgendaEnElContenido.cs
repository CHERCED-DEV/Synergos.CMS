using Microsoft.Extensions.Options;
using Synergos.CMS.Application.Configuration;
using Umbraco.Cms.Core.Web;

namespace Synergos.CMS.Web.Services.Catalog;

/// <summary>Si el catálogo del contenido ya ve un evento publicado dentro del sitio de la agenda.</summary>
public interface IAgendaEnElContenido
{
    /// <summary>
    /// Si el catálogo, por su propio recorrido de la caché publicada, encuentra el <c>siteRoot</c> de la agenda (el
    /// <c>brandKey</c> de <c>Synergos:Catalog:Scopes:Events</c>) y, entre sus eventos, el nodo <paramref name="nodo"/>.
    /// Nunca deja log.
    /// </summary>
    bool Ve(Guid nodo);
}

/// <summary>
/// La pregunta «¿el catálogo ve ya este evento en su sitio?», sin log (D-VERT-2.2). El molde de
/// <see cref="PortalDeTramitesEnElContenido"/>.
/// </summary>
/// <remarks>
/// Al publicar en lote —un import del árbol, una restauración, la caché sin calentar— un <c>eventPage</c> puede
/// publicarse antes de que el recorrido desde las raíces alcance su <c>siteRoot</c>. Preguntarle ahí al catálogo dejaba
/// un error en el log («no existe un siteRoot con brandKey 'eventos'», el rojo de usync-rebuild-check) y hacía que el
/// manejador de la oferta la RETIRARA. Usa el mismo recorrido que el catálogo
/// (<see cref="UmbracoEventCatalogSource.BuscarSitio"/>).
/// </remarks>
public sealed class AgendaEnElContenido : IAgendaEnElContenido
{
    private readonly IUmbracoContextAccessor _contexto;
    private readonly IOptionsMonitor<CatalogSettings> _ajustes;

    public AgendaEnElContenido(IUmbracoContextAccessor contexto, IOptionsMonitor<CatalogSettings> ajustes)
    {
        _contexto = contexto;
        _ajustes = ajustes;
    }

    /// <inheritdoc />
    public bool Ve(Guid nodo)
    {
        var marca = UmbracoEventCatalogSource.MarcaDelSitio(_ajustes.CurrentValue);
        if (marca is null || !_contexto.TryGetUmbracoContext(out var contexto) || contexto.Content is not { } cache)
        {
            return false;
        }

        var sitio = UmbracoEventCatalogSource.BuscarSitio(cache, marca);
        return sitio is not null && UmbracoEventCatalogSource.EventosDe(sitio).Any(e => e.Key == nodo);
    }
}
