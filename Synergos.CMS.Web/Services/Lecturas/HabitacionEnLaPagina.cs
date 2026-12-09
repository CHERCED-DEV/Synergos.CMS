using System.Text.Json;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Lo que pintan la página de una habitación (<c>Views/StayRoomPage.cshtml</c>) y la sección «Habitaciones» de la página de
/// su estadía (006, vuelta 5, D-006-P5): la ficha de la habitación con el parcial de la de la estadía, su «desde» de la
/// lectura <c>habitaciones</c>, «Reservar esta habitación» y sus datos estructurados.
/// </summary>
public static class HabitacionEnLaPagina
{
    /// <summary>El ancla de la reserva en la página de la estadía, adonde lleva «Reservar esta habitación».</summary>
    public const string AnclaDeLaReserva = "syn-stay-page-reserva";

    /// <summary>El parámetro con que el asistente abre con una habitación puesta (<c>?habitacion=STE</c>, D3).</summary>
    public const string Parametro = "habitacion";

    /// <summary>
    /// «Reservar esta habitación»: el asistente de SU estadía con la habitación puesta
    /// (<c>/viajes/torre-bocagrande-beach-resort/?habitacion=STE#syn-stay-page-reserva</c>). Sin la página de su estadía,
    /// null: no hay adónde llevar.
    /// </summary>
    public static string? Reservar(StayRoomDetail habitacion)
    {
        ArgumentNullException.ThrowIfNull(habitacion);
        return string.IsNullOrWhiteSpace(habitacion.StayUrl)
            ? null
            : ListadoDelCatalogoEnLaPagina.EnlaceConElId($"{habitacion.StayUrl}#{AnclaDeLaReserva}", Parametro, habitacion.Code);
    }

    /// <summary>La habitación en la forma que pinta el parcial de la ficha, con su «desde» si lo tiene.</summary>
    public static FichaDeLaEstadia Ficha(StayRoomDetail habitacion, string? desde)
    {
        ArgumentNullException.ThrowIfNull(habitacion);
        return new FichaDeLaEstadia(
            habitacion.Name.Trim(),
            string.Join(", ", new[] { habitacion.StayName, habitacion.City }
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)),
            null,
            string.IsNullOrWhiteSpace(habitacion.Description) ? null : habitacion.Description.Trim(),
            habitacion.Gallery
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => ImagenServida.Url(u, FichaDeLaEstadiaEnLaPagina.AnchoDeLaFoto)!)
                .ToList(),
            habitacion.Features.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).ToList(),
            [],
            string.IsNullOrWhiteSpace(desde) ? null : desde.Trim());
    }

    /// <summary>
    /// Las tarjetas de las habitaciones de la estadía <paramref name="estadia"/>, de la lectura <c>habitaciones</c> (con su
    /// foto, «Hasta N huéspedes» y su «desde»), cada una con su página: en Viajes, la de la estadía sí la enlaza. Sin
    /// habitaciones, o con la lectura caída, la lista vacía y la sección no se pinta.
    /// </summary>
    public static async Task<IReadOnlyList<TarjetaDelListado>> DeLaEstadiaAsync(
        IEnumerable<ILecturaDelCatalogo> lecturas,
        ICatalogSource<StayRoomDetail>? habitaciones,
        string? estadia,
        ILogger? log = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lecturas);
        if (string.IsNullOrWhiteSpace(estadia))
        {
            return [];
        }

        var tarjetas = await ListadoDelCatalogoEnLaPagina.LeerAsync(
            lecturas,
            CatalogoDeHabitaciones.Vertical,
            CatalogoDeHabitaciones.CampoCapacidad,
            ListadoDelCatalogoEnLaPagina.MaximoPermitido,
            new Dictionary<string, IReadOnlyList<string>> { [CatalogoDeHabitaciones.CampoEstadia] = new[] { estadia.Trim() } },
            log,
            cancellationToken);
        if (tarjetas.Count == 0 || habitaciones is null)
        {
            return tarjetas;
        }

        try
        {
            var paginas = (await habitaciones.GetAllAsync(cancellationToken: cancellationToken))
                .Where(h => string.Equals(h.StayId, estadia.Trim(), StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(h.Url))
                .GroupBy(h => h.Code, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Url, StringComparer.OrdinalIgnoreCase);
            return tarjetas.Select(t => paginas.TryGetValue(t.Id, out var url) ? t with { Url = url } : t).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "Las páginas de las habitaciones de {Estadia} no se pudieron leer; las tarjetas van sin enlace.", estadia);
            return tarjetas;
        }
    }

    /// <summary>
    /// Los datos estructurados de la página de la habitación (<c>schema.org/HotelRoom</c>), SÓLO con lo que la habitación
    /// dice de sí: su nombre, su página, sus fotos, cuántos caben y su estadía. Sin <c>offers</c>: el precio cambia por
    /// noche.
    /// </summary>
    /// <param name="origen">El esquema y el host de la petición, para las URL absolutas.</param>
    public static string DatosEstructurados(StayRoomDetail habitacion, string origen)
    {
        ArgumentNullException.ThrowIfNull(habitacion);
        var raiz = (origen ?? string.Empty).TrimEnd('/');
        string Absoluta(string url) => url.Contains("://", StringComparison.Ordinal) ? url : raiz + "/" + url.TrimStart('/');

        var datos = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "HotelRoom",
            ["name"] = habitacion.Name.Trim(),
        };
        if (!string.IsNullOrWhiteSpace(habitacion.Url))
        {
            datos["url"] = Absoluta(habitacion.Url);
        }
        var fotos = habitacion.Gallery.Where(g => !string.IsNullOrWhiteSpace(g)).Select(Absoluta).ToList();
        if (fotos.Count > 0)
        {
            datos["image"] = fotos;
        }
        if (habitacion.MaxGuests is { } huespedes && huespedes > 0)
        {
            datos["occupancy"] = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["@type"] = "QuantitativeValue",
                ["maxValue"] = huespedes,
            };
        }
        if (!string.IsNullOrWhiteSpace(habitacion.StayName))
        {
            var estadia = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["@type"] = "LodgingBusiness",
                ["name"] = habitacion.StayName.Trim(),
            };
            if (!string.IsNullOrWhiteSpace(habitacion.StayUrl))
            {
                estadia["url"] = Absoluta(habitacion.StayUrl);
            }
            datos["containedInPlace"] = estadia;
        }
        // System.Text.Json escapa «<» y «>» por defecto: el JSON no puede cerrar el <script> en el que va.
        return JsonSerializer.Serialize(datos);
    }
}
