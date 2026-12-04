using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.SynHost;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace Synergos.CMS.Web.Services.SynHost;

/// <summary>
/// <c>elementSynBookingWizard</c> → <see cref="BookingWizardProps"/>: lo que escribe el editor, más dónde vive
/// la API para el sitio de la petición (ADR 0137).
/// </summary>
/// <remarks>
/// El camino lo decide la misma regla que el portal de viajes, sobre el MISMO flujo
/// (<see cref="TravelShellResolutor.FlujoDeLaReserva"/>): una estadía es un viaje de un ítem (006-P4).
/// </remarks>
public sealed class BookingWizardResolutor : IResolutorSynHost<BookingWizardProps>
{
    private readonly IPublishedValueFallback _fallback;
    private readonly INegocioDelSitio<NegocioDeBookingWizard> _negocio;
    private readonly ICaminoDeLosFlujos _caminos;
    private readonly ILogger<BookingWizardResolutor> _log;

    public BookingWizardResolutor(
        IPublishedValueFallback fallback, INegocioDelSitio<NegocioDeBookingWizard> negocio, ICaminoDeLosFlujos caminos,
        ILogger<BookingWizardResolutor> log)
    {
        _fallback = fallback;
        _negocio = negocio;
        _caminos = caminos;
        _log = log;
    }

    public ElementoResuelto<BookingWizardProps> Resolver(IPublishedElement elemento)
    {
        var editor = new LectorDelEditor(elemento, _fallback, _log);
        var negocio = _negocio.Actual();

        // La estadía elegida (D-006-H1) es la identidad del asistente: su nombre y su slug, que limita la búsqueda a sus
        // habitaciones. Lo que no es una estadía (sin slug) no cuenta, y queda lo de siempre.
        // El asistente de un bloque lleva la estadía que eligió el editor; el de la PÁGINA de una estadía (006, vuelta 3) la
        // lleva a ella misma: el elemento es el stayListing.
        var estadia = elemento is IPublishedContent { ContentType.Alias: "stayListing" } propia
            ? propia
            : elemento.Value<IPublishedContent>(_fallback, "estadia");
        var slug = estadia?.Value<string>(_fallback, "staySlug")?.Trim().ToLowerInvariant();
        var nombre = string.IsNullOrEmpty(slug) ? null : estadia!.Value<string>(_fallback, "stayName")?.Trim();

        return new ElementoResuelto<BookingWizardProps>(new BookingWizardProps(
            DestinationLabel: string.IsNullOrEmpty(nombre) ? editor.Texto("destinationLabel") : nombre,
            ApiBase: negocio.ApiBase,
            BookingPath: _caminos.Decidir(TravelShellResolutor.FlujoDeLaReserva, negocio.BookingPath),
            Stay: string.IsNullOrEmpty(slug) ? null : slug));
    }
}
