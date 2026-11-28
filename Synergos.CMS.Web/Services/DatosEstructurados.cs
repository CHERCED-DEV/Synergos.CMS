using System.Globalization;
using System.Text.Json;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Web.Services;

/// <summary>
/// Lo que el JSON-LD dice del sitio y de un artículo, con la misma regla en cada vista (D-016-Z5): sólo lo que la página
/// muestra.
/// </summary>
public static class DatosEstructurados
{
    /// <summary>Alias del interruptor del perfil de autor que dice que firma un equipo y no una persona.</summary>
    public const string AliasEsUnEquipo = "authorIsTeam";

    /// <summary>
    /// El logo del sitio: el medio de logo de su tema. Sin él, nada; antes salía la foto para compartir, que no es un logo.
    /// </summary>
    public static string? Logo(BrandTheme? tema)
        => string.IsNullOrWhiteSpace(tema?.LogoLightUrl) ? null : tema.LogoLightUrl;

    /// <summary>
    /// Quien firma el artículo, como lo muestra la página: su nombre y su perfil. Un equipo es una Organization y una persona
    /// es una Person. Sin nombre no hay autor.
    /// </summary>
    public static string? Autor(string? nombre, string? url, bool esUnEquipo)
    {
        if (string.IsNullOrWhiteSpace(nombre))
        {
            return null;
        }

        var tipo = esUnEquipo ? "Organization" : "Person";
        var conUrl = string.IsNullOrWhiteSpace(url) ? string.Empty : $",\"url\":{JsonSerializer.Serialize(url)}";
        return $"{{\"@type\":\"{tipo}\",\"name\":{JsonSerializer.Serialize(nombre.Trim())}{conUrl}}}";
    }

    /// <summary>
    /// La raíz de la plataforma: una Organization y un WebSite en un <c>@graph</c>, con su nombre, su dirección y el logo que
    /// la página pinta (D-016-Z6).
    /// </summary>
    public static string DeLaRaiz(string? nombre, string url, string? logo)
    {
        var nombreJson = JsonSerializer.Serialize((nombre ?? string.Empty).Trim());
        var urlJson = JsonSerializer.Serialize(url);
        var logoJson = string.IsNullOrWhiteSpace(logo) ? string.Empty : $",\"logo\":{JsonSerializer.Serialize(logo)}";
        return "{\"@context\":\"https://schema.org\",\"@graph\":["
            + $"{{\"@type\":\"Organization\",\"name\":{nombreJson},\"url\":{urlJson}{logoJson}}},"
            + $"{{\"@type\":\"WebSite\",\"name\":{nombreJson},\"url\":{urlJson}}}]}}";
    }

    /// <summary>
    /// Una fecha con la zona del sitio (<c>2026-06-22T00:00:00-05:00</c>). <paramref name="origen"/> es la zona en que está
    /// escrita: la del sitio para la que escribe el editor, la del servidor para las que pone Umbraco. Una en UTC se toma
    /// como UTC.
    /// </summary>
    public static string Fecha(DateTime fecha, TimeZoneInfo origen, TimeZoneInfo zona)
    {
        ArgumentNullException.ThrowIfNull(origen);
        ArgumentNullException.ThrowIfNull(zona);

        var utc = fecha.Kind == DateTimeKind.Utc
            ? fecha
            : TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(fecha, DateTimeKind.Unspecified), origen);
        var enLaZona = TimeZoneInfo.ConvertTime(new DateTimeOffset(utc, TimeSpan.Zero), zona);
        return enLaZona.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
    }
}
