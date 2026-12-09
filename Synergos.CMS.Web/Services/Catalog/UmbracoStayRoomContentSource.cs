using Synergos.CMS.Interfaces;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace Synergos.CMS.Web.Services.Catalog;

/// <summary>
/// Las habitaciones que el editor escribió como <c>stayRoom</c>, hijas de su <c>stayListing</c> (006, vuelta 5, D-006-P5
/// D1): las de las estadías que sirve <see cref="UmbracoStayContentSource"/>, en el orden del árbol. Sólo LEE; las reglas
/// son de <see cref="StayRoomContentRules"/>.
/// </summary>
/// <remarks>
/// Una habitación cuyo código su estadía no declara no sale de aquí: así ni se lista ni tiene página
/// (<c>StayRoomController</c> responde 404).
/// </remarks>
public sealed class UmbracoStayRoomContentSource : ICatalogSource<StayRoomDetail>
{
    private const string StayRoomAlias = "stayRoom";

    private readonly UmbracoStayContentSource _estadias;
    private readonly ILogger<UmbracoStayRoomContentSource> _logger;

    public UmbracoStayRoomContentSource(UmbracoStayContentSource estadias, ILogger<UmbracoStayRoomContentSource> logger)
    {
        _estadias = estadias ?? throw new ArgumentNullException(nameof(estadias));
        _logger = logger;
    }

    /// <param name="scope">Se IGNORA, como en la fuente de las estadías: el scope es del despliegue.</param>
    /// <param name="cancellationToken">Cancelación del request en curso.</param>
    public Task<IReadOnlyList<StayRoomDetail>> GetAllAsync(string? scope = null, CancellationToken cancellationToken = default)
    {
        var habitaciones = new List<StayRoomDetail>();
        foreach (var (nodo, estadia) in _estadias.Leer(avisar: false))
        {
            var contenido = nodo.Children?
                .Where(h => string.Equals(h.ContentType.Alias, StayRoomAlias, StringComparison.Ordinal))
                .Select(Read)
                .ToList() ?? [];
            if (contenido.Count == 0)
            {
                continue;
            }

            var result = StayRoomContentRules.BuildRooms(estadia, contenido, habitaciones.Count);
            foreach (var issue in result.Issues)
            {
                _logger.LogWarning("UmbracoStayRoomContentSource: {Issue}", issue.Message);
            }
            habitaciones.AddRange(result.Value);
        }

        return Task.FromResult<IReadOnlyList<StayRoomDetail>>(habitaciones);
    }

    /// <summary><c>stayRoom</c> → el record plano que consumen las reglas. Solo LEE.</summary>
    private static StayRoomContent Read(IPublishedContent node) => new(
        Code: node.Value<string>("roomTypeCode"),
        Name: node.Value<string>("roomName"),
        MaxGuests: node.Value<int>("roomMaxGuests"),
        Description: node.Value<string>("roomDescription"),
        Gallery: UmbracoStayContentSource.ReadGallery(node, "roomGallery"),
        Features: UmbracoStayContentSource.ReadTextList(node, "roomFeatures"),
        Url: UmbracoStayContentSource.UrlDe(node));
}
