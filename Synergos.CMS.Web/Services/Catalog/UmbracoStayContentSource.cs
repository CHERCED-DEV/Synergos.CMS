using System.Globalization;
using Microsoft.Extensions.Options;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Umbraco.Cms.Core.Dictionary;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Web;

namespace Synergos.CMS.Web.Services.Catalog;

/// <summary>
/// El inventario de estadías respaldado por el CONTENIDO del CMS: sirve los
/// <c>stayListing</c> que el hotelero autoró, en vez del seed hardcodeado.
/// </summary>
/// <remarks>
/// <b>Cuarto vertical con esta forma</b> (Tienda, Eventos, Inmobiliaria y ahora Booking).
/// Booking era el último con catálogo y CERO superficie CMS: las cuatro estadías vivían
/// sembradas en C# dentro de <c>StubStayContentProvider</c>, así que un hotelero no podía
/// publicar la quinta.
///
/// <para>Es la ÚNICA clase de Booking que toca Umbraco. Las reglas viven en
/// <see cref="StayContentRules"/>, que es pura; el proveedor y el controller siguen sin saber
/// que esto existe (ADR 0002).</para>
///
/// <para><b>Se activa con <c>Synergos:Catalog:Sources:Booking = cms</c></b> y el rollback es esa
/// misma línea a <c>demo</c>, sin redespliegue.</para>
/// </remarks>
public sealed class UmbracoStayContentSource : ICatalogSource<StayDetail>
{
    internal const string Vertical = "Booking";

    /// <summary>La propiedad «Página de "Mi reserva"» del <c>stayListing</c> (D-006-H3).</summary>
    internal const string ReservationPageAlias = "stayReservationPage";

    private const string StayListingAlias = "stayListing";
    private const string SiteRootAlias = "siteRoot";

    private readonly IUmbracoContextAccessor _umbracoContextAccessor;
    private readonly IOptionsMonitor<CatalogSettings> _settings;
    private readonly ICultureDictionaryFactory _dictionaryFactory;
    private readonly ILogger<UmbracoStayContentSource> _logger;

    public UmbracoStayContentSource(
        IUmbracoContextAccessor umbracoContextAccessor,
        IOptionsMonitor<CatalogSettings> settings,
        ICultureDictionaryFactory dictionaryFactory,
        ILogger<UmbracoStayContentSource> logger)
    {
        _umbracoContextAccessor = umbracoContextAccessor;
        _settings = settings;
        _dictionaryFactory = dictionaryFactory;
        _logger = logger;
    }

    /// <param name="scope">
    /// Se IGNORA, igual que en las otras tres fuentes: el scope de este catálogo no es del
    /// request sino del deploy, y vive en <c>Synergos:Catalog:Scopes:Booking</c>.
    /// </param>
    /// <param name="cancellationToken">Cancelación del request en curso.</param>
    public Task<IReadOnlyList<StayDetail>> GetAllAsync(
        string? scope = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<StayDetail>>(Leer(avisar: true).Select(e => e.Estadia).ToList());

    /// <summary>
    /// Las estadías servibles con su nodo, en el orden del árbol: las habitaciones de cada una son hijas de su nodo
    /// (<see cref="UmbracoStayRoomContentSource"/>, 006 vuelta 5).
    /// </summary>
    /// <param name="avisar">Si emite al log lo que falta; quien sólo necesita los nodos no repite los avisos.</param>
    internal IReadOnlyList<(IPublishedContent Nodo, StayDetail Estadia)> Leer(bool avisar)
    {
        var (sitio, nodes) = ResolveNodes();
        if (sitio is null || nodes.Count == 0)
        {
            return [];
        }

        // Las etiquetas se resuelven UNA vez por llamada, no una por estadía: son las mismas
        // nueve para todo el catálogo y cada lectura del diccionario es una búsqueda. Y en la cultura del sitio: la ficha
        // se pide a la API, que no es una página (D-VERT-2.3).
        var cultura = CulturaDelCatalogo.De(_umbracoContextAccessor, sitio);
        var specLabels = ResolveSpecLabels(cultura);
        var reviewLabels = ResolveReviewLabels(cultura);

        var stays = new List<(IPublishedContent Nodo, StayDetail Estadia)>(nodes.Count);
        for (var lugar = 0; lugar < nodes.Count; lugar++)
        {
            var node = nodes[lugar];
            var result = StayContentRules.BuildStay(Read(node), specLabels, reviewLabels);
            if (avisar)
            {
                Emit(result.Issues);
            }

            if (result.Value is not null)
            {
                // Cada stayListing es una página (StayListingController, 006 vuelta 3): su URL viaja con la estadía para que
                // la lectura genérica la ofrezca (D2 = A) y una tarjeta lleve a ella. Con ella va la página de «Mi reserva»
                // que la estadía declara, adonde lleva el correo de su reserva (D-006-H3). Y su lugar en el árbol, que es el
                // orden que le dio el editor: la lectura lista en ese orden (D-006-P4b).
                stays.Add((node, result.Value with
                {
                    Url = UrlDe(node),
                    ReservationPageUrl = UrlDe(node.Value<IPublishedContent>(ReservationPageAlias)),
                    TreeOrder = lugar,
                }));
            }
        }

        if (!avisar)
        {
            return stays;
        }

        // Los códigos duplicados solo se ven con el catálogo entero en la mano, así que la
        // comprobación va acá y no dentro de la proyección de cada nodo.
        Emit(StayContentRules.FindRoomTypeCollisions(stays.Select(s => s.Estadia).ToList()));

        var skipped = nodes.Count - stays.Count;
        if (skipped > 0)
        {
            // El conteo va en UNA línea al final: "se omitieron 7 de 24" es lo que hace ver que
            // la siembra está mal; siete advertencias sueltas entre el ruido del log, no.
            _logger.LogWarning(
                "UmbracoStayContentSource: se omitieron {Skipped} de {Total} stayListing por datos incompletos.",
                skipped, nodes.Count);
        }

        return stays;
    }

    private void Emit(IReadOnlyList<EventContentIssue> issues)
    {
        foreach (var issue in issues)
        {
            if (issue.Level == EventContentIssueLevel.Error)
            {
                _logger.LogError("UmbracoStayContentSource: {Issue}", issue.Message);
            }
            else
            {
                _logger.LogWarning("UmbracoStayContentSource: {Issue}", issue.Message);
            }
        }
    }

    /// <summary>
    /// El siteRoot configurado y los <c>stayListing</c> publicados bajo él, en el orden del árbol: el recorrido en
    /// profundidad que hace el backoffice, cada nivel por su orden (D-006-P4b).
    /// </summary>
    private (IPublishedContent? Sitio, IReadOnlyList<IPublishedContent> Nodes) ResolveNodes()
    {
        if (!_umbracoContextAccessor.TryGetUmbracoContext(out var umbracoContext) || umbracoContext.Content is null)
        {
            // Fuera de un contexto de Umbraco no hay contenido que servir. Catálogo vacío y no
            // una excepción: la pantalla se degrada, no revienta.
            _logger.LogWarning("UmbracoStayContentSource: sin UmbracoContext; se sirve catálogo vacío.");
            return (null, Array.Empty<IPublishedContent>());
        }

        var brandKey = _settings.CurrentValue.Scopes.TryGetValue(Vertical, out var b) && !string.IsNullOrWhiteSpace(b)
            ? b.Trim()
            : null;

        if (string.IsNullOrWhiteSpace(brandKey))
        {
            // SIN scope NO se sirve nada. Fallar cerrado y ruidoso es lo correcto para un error
            // de configuración: servir sin acotar mezclaría el inventario de todos los
            // siteRoots, en silencio.
            _logger.LogError(
                "UmbracoStayContentSource: falta Synergos:Catalog:Scopes:{Vertical}. NO se sirve catálogo.",
                Vertical);
            return (null, Array.Empty<IPublishedContent>());
        }

        var siteRoot = umbracoContext.Content.GetAtRoot()
            .SelectMany(r => r.DescendantsOrSelf<IPublishedContent>())
            .FirstOrDefault(c => string.Equals(c.ContentType.Alias, SiteRootAlias, StringComparison.Ordinal)
                && string.Equals(c.Value<string>("brandKey"), brandKey, StringComparison.OrdinalIgnoreCase));

        if (siteRoot is null)
        {
            _logger.LogError("UmbracoStayContentSource: no existe un siteRoot con brandKey '{BrandKey}'.", brandKey);
            return (null, Array.Empty<IPublishedContent>());
        }

        return (siteRoot, siteRoot.DescendantsOfType(StayListingAlias).ToList());
    }

    /// <summary>
    /// Las etiquetas de las características, del Dictionary uSync con respaldo en es-CO.
    /// </summary>
    /// <remarks>
    /// El respaldo NO es defensa de más: el Dictionary se aplica con un Import manual, así que
    /// entre el despliegue del código y ese Import las claves no existen todavía. Sin respaldo
    /// la ficha saldría con etiquetas en blanco —o con la clave cruda, según el proveedor— en
    /// esa ventana.
    /// </remarks>
    private StaySpecLabels ResolveSpecLabels(CultureInfo cultura)
    {
        var dictionary = _dictionaryFactory.CreateDictionary(cultura);

        return new StaySpecLabels(
            Rooms: Translate(dictionary, "Stay.Spec.Rooms", "Habitaciones"),
            MaxGuests: Translate(dictionary, "Stay.Spec.MaxGuests", "Huéspedes máx. por habitación"),
            RoomSize: Translate(dictionary, "Stay.Spec.RoomSize", "Tamaño promedio"),
            CheckIn: Translate(dictionary, "Stay.Spec.CheckIn", "Check-in"),
            CheckOut: Translate(dictionary, "Stay.Spec.CheckOut", "Check-out"));
    }

    /// <summary>
    /// Los nombres de los cuatro ejes de reseñas, del Dictionary uSync con respaldo en es-CO.
    /// </summary>
    private StayReviewLabels ResolveReviewLabels(CultureInfo cultura)
    {
        var dictionary = _dictionaryFactory.CreateDictionary(cultura);

        return new StayReviewLabels(
            Cleanliness: Translate(dictionary, "Stay.Review.Cleanliness", "Limpieza"),
            Location: Translate(dictionary, "Stay.Review.Location", "Ubicación"),
            Service: Translate(dictionary, "Stay.Review.Service", "Servicio"),
            Value: Translate(dictionary, "Stay.Review.Value", "Relación precio-calidad"));
    }

    private static string Translate(ICultureDictionary dictionary, string key, string fallback)
    {
        var value = dictionary[key];
        // Umbraco devuelve cadena vacía cuando la clave no existe, y en algunos proveedores
        // devuelve la clave misma. Ninguna de las dos es una etiqueta.
        return string.IsNullOrWhiteSpace(value) || string.Equals(value, key, StringComparison.Ordinal)
            ? fallback
            : value;
    }

    /// <summary>
    /// <c>stayListing</c> → el record plano que consumen las reglas. Solo LEE.
    /// </summary>
    private static StayListingContent Read(IPublishedContent node) => new(
        Slug: node.Value<string>("staySlug"),
        Name: node.Value<string>("stayName"),
        City: node.Value<string>("stayCity"),
        Region: node.Value<string>("stayRegion"),
        Description: node.Value<string>("stayDescription"),
        Gallery: ReadGallery(node, "stayGallery"),
        Amenities: ReadTextList(node, "stayAmenities"),
        RoomTypeCodes: ReadTextList(node, "stayRoomTypeCodes"),
        Rooms: node.Value<int>("stayRooms"),
        MaxGuests: node.Value<int>("stayMaxGuests"),
        RoomSizeM2: node.Value<int>("stayRoomSizeM2"),
        CheckIn: ReadTime(node, "stayCheckIn"),
        CheckOut: ReadTime(node, "stayCheckOut"),
        Address: node.Value<string>("stayAddress"),
        Lat: ReadCoordinate(node, "stayLat"),
        Lng: ReadCoordinate(node, "stayLng"),
        ReviewAverage: node.Value<decimal>("stayReviewAverage"),
        ReviewCount: node.Value<int>("stayReviewCount"),
        ReviewHighlight: node.Value<string>("stayReviewHighlight"),
        ScoreCleanliness: node.Value<decimal>("stayScoreCleanliness"),
        ScoreLocation: node.Value<decimal>("stayScoreLocation"),
        ScoreService: node.Value<decimal>("stayScoreService"),
        ScoreValue: node.Value<decimal>("stayScoreValue"));

    /// <summary>
    /// Las URLs de la galería, en el orden en que el hotelero las puso.
    /// </summary>
    /// <remarks>
    /// El picker está configurado MÚLTIPLE, así que se pide como colección. Pedirlo en singular
    /// devolvería solo la primera y la ficha se quedaría con una foto.
    /// </remarks>
    internal static IReadOnlyList<string> ReadGallery(IPublishedContent node, string alias)
    {
        var media = node.Value<IEnumerable<IPublishedContent>>(alias);
        if (media is null)
        {
            return Array.Empty<string>();
        }

        return media
            .Select(m => m?.Url() ?? string.Empty)
            .Where(u => u.Length > 0)
            .ToList();
    }

    /// <summary>La URL de una página publicada, o null si no tiene ruta (Umbraco dice «#»).</summary>
    internal static string? UrlDe(IPublishedContent? pagina)
    {
        var url = pagina?.Url();
        return string.IsNullOrWhiteSpace(url) || url == "#" ? null : url;
    }

    internal static IReadOnlyList<string> ReadTextList(IPublishedContent node, string alias)
        => node.Value<IEnumerable<string>>(alias)?.ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();

    /// <summary>
    /// La hora del selector, o null si el hotelero la dejó vacía.
    /// </summary>
    /// <remarks>
    /// El editor es <c>Umbraco.DateTime</c> con formato <c>HH:mm</c>, así que guarda un
    /// <c>DateTime</c> completo del que aquí solo importa la hora. Un campo vacío devuelve
    /// <c>default(DateTime)</c> —año 1—, y esa es la forma de distinguir "sin autorar" de
    /// "medianoche": sin la distinción, toda propiedad sin check-in declararía entrada a las
    /// 12:00 a. m.
    /// </remarks>
    private static TimeOnly? ReadTime(IPublishedContent node, string alias)
    {
        return node.FechaDelEditor(alias) is { } valor ? TimeOnly.FromDateTime(valor) : null;
    }

    /// <summary>
    /// Una coordenada del picker decimal, o null si el hotelero la dejó vacía.
    /// </summary>
    /// <remarks>
    /// <c>Umbraco.Decimal</c> devuelve <c>0</c> tanto para "vacío" como para el cero real, y
    /// aquí la diferencia importa: (0, 0) es el contrato de "sin pin", mientras que un 0 en UNA
    /// sola coordenada es media coordenada y hay que avisarlo.
    /// </remarks>
    private static double? ReadCoordinate(IPublishedContent node, string alias)
    {
        var value = node.Value<decimal>(alias);
        return value == 0m ? null : (double)value;
    }
}
