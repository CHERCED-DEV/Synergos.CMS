using System.Globalization;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// Los eventos en las lecturas genéricas (D-VERT-3, tanda 1): <c>api/lecturas/eventos/…</c> lista lo que lista la agenda
/// de la app, con el mismo descriptor, y la ficha es la del evento.
/// </summary>
/// <remarks>
/// <para><b>Sobre la fachada, no sobre la fuente de contenido.</b> La agenda mezcla los eventos que publicó el
/// organizador, y su versión gana a la del <c>eventPage</c> (<see cref="CatalogEventCatalogProvider"/>): leer la fuente
/// sola daría otra agenda.</para>
///
/// <para>La fecha y el lugar viajan en la tarjeta y en la ficha. El precio es el «desde» del evento, y sólo cuando lo
/// tiene: un cero no es un dato.</para>
/// </remarks>
public static class CatalogoDeEventos
{
    /// <summary>La clave de Eventos en <c>api/lecturas/{vertical}</c>.</summary>
    public const string Vertical = "eventos";

    /// <summary>Los eventos de la agenda como lectura genérica.</summary>
    public static ILecturaDelCatalogo Lectura(IEventCatalogProvider eventos, CatalogSettings ajustes, IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(eventos);
        ArgumentNullException.ThrowIfNull(ajustes);
        var proyeccion = Proyeccion(precios);
        return new LecturaDelCatalogo<EventSummary>(
            Vertical,
            new FuenteDeLaFachada<EventSummary>(ct => eventos.SearchAsync(null, ct)),
            new InMemoryCatalogIndex<EventSummary>(StubEventCatalogProvider.Descriptor, ajustes),
            proyeccion,
            ajustes.MaxTake,
            async (id, ct) => await eventos.GetEventAsync(id, ct).ConfigureAwait(false) is { } evento
                ? Ficha(evento, precios)
                : null);
    }

    /// <summary>Un evento en la forma neutra: su tarjeta con la fecha, el lugar y el precio desde.</summary>
    internal static ProyeccionDelCatalogo<EventSummary> Proyeccion(IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(precios);
        return new ProyeccionDelCatalogo<EventSummary>(
            Id: e => e.Id,
            Elemento: e => Elemento(e, precios),
            Ficha: e => new FichaDelCatalogo(Elemento(e, precios), string.Empty, Imagenes(e), [], []));
    }

    /// <summary>La ficha del evento: su descripción y cada localidad con su precio y lo que queda.</summary>
    internal static FichaDelCatalogo Ficha(EventDetail evento, IPriceFormatter precios) => new(
        Elemento: Elemento(evento.Summary, precios),
        Descripcion: evento.Description ?? string.Empty,
        Imagenes: Imagenes(evento.Summary),
        Opciones: (evento.Tiers ?? [])
            .Select(t => new OpcionDelElemento(t.Code, t.Name, new Precio(t.Price, t.Currency, precios.Format(t.Price, t.Currency)), t.Remaining))
            .ToList(),
        Preguntas: []);

    private static ElementoDelCatalogo Elemento(EventSummary e, IPriceFormatter precios)
    {
        var atributos = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["fecha"] = e.StartUtc.ToString("o", CultureInfo.InvariantCulture),
        };
        Poner(atributos, "lugar", e.Venue);
        Poner(atributos, "ciudad", e.City);
        Poner(atributos, "categoria", e.Category);
        Poner(atributos, "modalidad", e.Mode);

        return new ElementoDelCatalogo(
            Id: e.Id,
            Titulo: e.Title,
            Imagen: string.IsNullOrWhiteSpace(e.ImageUrl) ? null : e.ImageUrl,
            Precio: e.PriceFrom > 0 ? new Precio(e.PriceFrom, e.Currency, precios.Format(e.PriceFrom, e.Currency)) : null,
            PrecioAntes: null,
            Calificacion: null,
            Disponibles: null,
            Atributos: atributos);
    }

    private static IReadOnlyList<string> Imagenes(EventSummary e)
        => string.IsNullOrWhiteSpace(e.ImageUrl) ? [] : [e.ImageUrl];

    private static void Poner(Dictionary<string, string> atributos, string clave, string? valor)
    {
        if (!string.IsNullOrWhiteSpace(valor))
        {
            atributos[clave] = valor.Trim();
        }
    }
}
