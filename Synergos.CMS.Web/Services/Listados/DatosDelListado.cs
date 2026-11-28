using System.Globalization;
using System.Text.Json.Nodes;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Web.Services.Listados;

/// <summary>
/// El JSON-LD de las filas de un listado (D-016-Z6): un objeto de schema.org por fila, con lo que la fila muestra y nada
/// más. Sale junto al <c>&lt;synergos-data-grid&gt;</c>, donde la página pinta esas mismas filas.
/// </summary>
public static class DatosDelListado
{
    /// <summary>Los objetos en un <c>@graph</c>, o <c>null</c> si no hay ninguno.</summary>
    public static string? Grafo(IEnumerable<JsonObject> objetos)
    {
        var lista = new JsonArray(objetos.Cast<JsonNode>().ToArray());
        if (lista.Count == 0)
        {
            return null;
        }

        return new JsonObject
        {
            ["@context"] = "https://schema.org",
            ["@graph"] = lista,
        }.ToJsonString();
    }

    /// <summary>
    /// Un Event: su nombre, el día (en la zona del sitio, como lo dice la fila; la fila no muestra la hora), el lugar y el
    /// precio desde, con su moneda. Un precio en cero o sin moneda no se anuncia.
    /// </summary>
    public static JsonObject Evento(EventSummary evento, TimeZoneInfo zona)
    {
        ArgumentNullException.ThrowIfNull(evento);
        ArgumentNullException.ThrowIfNull(zona);

        var lugar = new JsonObject
        {
            ["@type"] = "Place",
            ["name"] = string.IsNullOrWhiteSpace(evento.Venue) ? evento.City : evento.Venue,
        };
        if (!string.IsNullOrWhiteSpace(evento.City))
        {
            lugar["address"] = new JsonObject { ["@type"] = "PostalAddress", ["addressLocality"] = evento.City };
        }

        var objeto = new JsonObject
        {
            ["@type"] = "Event",
            ["name"] = evento.Title,
            ["startDate"] = TimeZoneInfo.ConvertTime(evento.StartUtc, zona).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["location"] = lugar,
        };
        if (evento.PriceFrom > 0 && !string.IsNullOrWhiteSpace(evento.Currency))
        {
            objeto["offers"] = new JsonObject
            {
                ["@type"] = "AggregateOffer",
                ["lowPrice"] = Importe(evento.PriceFrom),
                ["priceCurrency"] = evento.Currency,
            };
        }

        return objeto;
    }

    /// <summary>
    /// Un Course: su nombre, su nivel, su duración y su precio (cero si es gratis), con su moneda. Sin moneda no se anuncia
    /// el precio.
    /// </summary>
    public static JsonObject Curso(CourseSummary curso)
    {
        ArgumentNullException.ThrowIfNull(curso);

        var objeto = new JsonObject
        {
            ["@type"] = "Course",
            ["name"] = curso.Title,
        };
        if (!string.IsNullOrWhiteSpace(curso.Level))
        {
            objeto["educationalLevel"] = curso.Level;
        }

        if (curso.DurationMinutes > 0)
        {
            objeto["timeRequired"] = $"PT{curso.DurationMinutes.ToString(CultureInfo.InvariantCulture)}M";
        }

        if (!string.IsNullOrWhiteSpace(curso.Currency) && (curso.IsFree || curso.Price > 0))
        {
            objeto["offers"] = new JsonObject
            {
                ["@type"] = "Offer",
                ["price"] = curso.IsFree ? "0" : Importe(curso.Price),
                ["priceCurrency"] = curso.Currency,
            };
        }

        return objeto;
    }

    private static string Importe(decimal monto) => monto.ToString("0.##", CultureInfo.InvariantCulture);
}
