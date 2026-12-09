using Synergos.CMS.Web.Controllers;

namespace Synergos.CMS.Web.Services;

/// <summary>
/// Los tipos SIN plantilla cuya página pinta un controlador del tipo (route hijacking): el nodo tiene su URL y contesta
/// 200 aunque Umbraco no tenga una plantilla con qué pintarlo (D-001-E1, la corrección de D-016-Q7b).
/// </summary>
/// <remarks>
/// <para><b>Es la ÚNICA lista.</b> De aquí lee el sitemap (<see cref="SitemapController.EsPagina(Umbraco.Cms.Core.Models.PublishedContent.IPublishedContent)"/>),
/// y una prueba fija las dos direcciones: todo controlador de un tipo sin plantilla está aquí, y cada tipo de aquí tiene
/// su controlador y no tiene plantilla. Antes de esta lista, las 6 estadías de Viajes daban 200 y no estaban en el
/// sitemap. Las habitaciones (<c>stayRoom</c>, D-006-P5) entran igual.</para>
/// <para><b>El menú NO la lee:</b> <see cref="NavegacionDelSitio.EsPagina"/> sigue con la plantilla, para que ni una
/// estadía ni un curso se cuelen en la cabecera o en el pie.</para>
/// </remarks>
public static class PaginasDeUnControlador
{
    /// <summary>El alias del tipo y el controlador que pinta su página.</summary>
    public static readonly IReadOnlyDictionary<string, Type> Tipos = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        ["stayListing"] = typeof(StayListingController),
        ["coursePage"] = typeof(CoursePageController),
        ["stayRoom"] = typeof(StayRoomController),
    };

    /// <summary>Si un controlador pinta la página de los nodos de ese tipo.</summary>
    public static bool Pinta(string? alias) => alias is not null && Tipos.ContainsKey(alias);
}
