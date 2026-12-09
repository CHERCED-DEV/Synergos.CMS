using System.Text.Json;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>Lo que pinta la ficha: la estadía tal como la autoró el hotelero, con las fotos ya al ancho en que se ven.</summary>
/// <param name="Desde">
/// El «desde» de la estadía con su rótulo («Desde $ 198.000 por noche»), el MISMO de su tarjeta (006, vuelta 4), o null:
/// sin «desde» la ficha sale como antes.
/// </param>
public sealed record FichaDeLaEstadia(
    string Nombre,
    string Lugar,
    string? Direccion,
    string? Descripcion,
    IReadOnlyList<string> Fotos,
    IReadOnlyList<string> Servicios,
    IReadOnlyList<StaySpec> Datos,
    string? Desde = null);

/// <summary>
/// Lo que pinta el parcial de la ficha (<c>Elements/Comp/_FichaDeLaEstadia</c>): la ficha y lo que pone quien la coloca.
/// Lo usan el bloque «Ficha de la estadía» y la página de la estadía (006, vuelta 3).
/// </summary>
/// <param name="Titulo">El encabezado de la ficha; <c>null</c> en la página de la estadía, que ya tiene su h1.</param>
public sealed record FichaEnLaPagina(
    FichaDeLaEstadia Ficha,
    string? Titulo,
    string? Subtitulo,
    string? CtaLabel,
    string? CtaUrl,
    string Clases);

/// <summary>
/// Lo que pinta el bloque «Ficha de la estadía» (<c>elementCompStayDetail</c>, 006-viajes-hoteles D-006-H1): el sitio de
/// Hoteles es el de UNA estadía del catálogo, y la ficha la LEE del <c>stayListing</c> que el editor eligió, por el mismo
/// proveedor que sirve la ficha de Viajes. No copia nada: si el hotelero cambia una foto, cambia en los dos sitios.
/// </summary>
/// <remarks>
/// La estadía se busca por su slug y se acepta sólo si el slug es el suyo: el proveedor también resuelve por código de
/// habitación, y un «STD» no es una estadía (el mismo criterio de <c>BookingController.Search</c>). Sin estadía elegida,
/// con una que no existe o con la lectura caída, el bloque no pinta nada (se degrada por AUSENCIA). Las reseñas no van:
/// una estadía de muestra no tiene opiniones (D-016-C25), y la ficha no inventa las que no hay.
/// </remarks>
public static class FichaDeLaEstadiaEnLaPagina
{
    /// <summary>El ancho al que se sirven las fotos de la galería.</summary>
    public const int AnchoDeLaFoto = 960;

    /// <summary>La ficha de la estadía con <paramref name="slug"/>, o null si no hay una que pintar.</summary>
    public static async Task<FichaDeLaEstadia?> LeerAsync(
        IStayContentProvider? estadias,
        string? slug,
        ILogger? log = null,
        CancellationToken cancellationToken = default)
        => await EstadiaAsync(estadias, slug, log, cancellationToken) is { } estadia ? Ficha(estadia) : null;

    /// <summary>
    /// El «desde» de la estadía <paramref name="id"/> con su rótulo, leído de la lectura de Viajes: el mismo que pinta su
    /// tarjeta (006, vuelta 4, D-006-P4). Sin lectura, sin «desde» o con la lectura caída, null: la ficha sale sin precio.
    /// </summary>
    public static Task<string?> DesdeAsync(
        IEnumerable<ILecturaDelCatalogo>? lecturas,
        string? id,
        ILogger? log = null,
        CancellationToken cancellationToken = default)
        => DesdeDelVerticalAsync(lecturas, CatalogoDeEstadias.Vertical, id, log, cancellationToken);

    /// <summary>
    /// El «desde» con su rótulo del elemento <paramref name="id"/> de la lectura <paramref name="vertical"/>: el de una
    /// estadía, o el de una habitación (<c>habitaciones</c>, vuelta 5), el mismo que pinta su tarjeta. Sin él, null.
    /// </summary>
    public static async Task<string?> DesdeDelVerticalAsync(
        IEnumerable<ILecturaDelCatalogo>? lecturas,
        string vertical,
        string? id,
        ILogger? log = null,
        CancellationToken cancellationToken = default)
    {
        if (lecturas?.DelVertical(vertical) is not { } lectura || string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        try
        {
            var elementos = await lectura.ElementosAsync([id.Trim()], cancellationToken);
            var elemento = elementos.Count > 0 ? elementos[0] : null;
            return string.IsNullOrWhiteSpace(elemento?.Precio?.Rotulo) ? null : elemento.Precio.Rotulo.Trim();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "El «desde» de {Id} en {Vertical} no se pudo leer; la ficha sale sin precio.", id, vertical);
            return null;
        }
    }

    /// <summary>
    /// La estadía con <paramref name="slug"/>, con el criterio del slug EXACTO (un código de habitación no es una
    /// estadía), o null si no la hay o la lectura falla.
    /// </summary>
    public static async Task<StayDetail?> EstadiaAsync(
        IStayContentProvider? estadias,
        string? slug,
        ILogger? log = null,
        CancellationToken cancellationToken = default)
    {
        var buscado = slug?.Trim();
        if (estadias is null || string.IsNullOrEmpty(buscado))
        {
            return null;
        }

        try
        {
            var estadia = await estadias.GetStayAsync(buscado, cancellationToken);
            return estadia is not null && string.Equals(estadia.StayId, buscado, StringComparison.OrdinalIgnoreCase)
                ? estadia
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "La estadía {Estadia} no se pudo leer; la ficha no se pinta.", buscado);
            return null;
        }
    }

    /// <summary>
    /// Los datos estructurados de la página de la estadía (<c>schema.org/LodgingBusiness</c>), SÓLO con lo que la estadía
    /// dice de sí: su nombre, su ciudad, su región y sus fotos (con la URL absoluta). Ni calificación ni precios: una
    /// estadía de muestra no tiene opiniones, y el precio depende de las fechas.
    /// </summary>
    /// <param name="origen">El esquema y el host de la petición (<c>https://synergos.local</c>), para las URL absolutas.</param>
    public static string DatosEstructurados(StayDetail estadia, string origen, string? urlDeLaPagina)
    {
        ArgumentNullException.ThrowIfNull(estadia);
        var raiz = (origen ?? string.Empty).TrimEnd('/');
        string Absoluta(string url) => url.Contains("://", StringComparison.Ordinal) ? url : raiz + "/" + url.TrimStart('/');

        var datos = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "LodgingBusiness",
            ["name"] = estadia.Name.Trim(),
        };
        if (!string.IsNullOrWhiteSpace(urlDeLaPagina))
        {
            datos["url"] = Absoluta(urlDeLaPagina);
        }
        var fotos = estadia.Gallery.Where(g => !string.IsNullOrWhiteSpace(g)).Select(Absoluta).ToList();
        if (fotos.Count > 0)
        {
            datos["image"] = fotos;
        }
        var direccion = new Dictionary<string, object>(StringComparer.Ordinal) { ["@type"] = "PostalAddress" };
        if (!string.IsNullOrWhiteSpace(estadia.City))
        {
            direccion["addressLocality"] = estadia.City.Trim();
        }
        if (!string.IsNullOrWhiteSpace(estadia.Region))
        {
            direccion["addressRegion"] = estadia.Region.Trim();
        }
        if (direccion.Count > 1)
        {
            datos["address"] = direccion;
        }
        // System.Text.Json escapa «<» y «>» por defecto: el JSON no puede cerrar el <script> en el que va.
        return JsonSerializer.Serialize(datos);
    }

    /// <summary>La estadía en la forma que pinta la vista.</summary>
    public static FichaDeLaEstadia Ficha(StayDetail estadia)
    {
        ArgumentNullException.ThrowIfNull(estadia);
        return new FichaDeLaEstadia(
            estadia.Name.Trim(),
            string.Join(", ", new[] { estadia.City, estadia.Region }
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)),
            string.IsNullOrWhiteSpace(estadia.Address) ? null : estadia.Address.Trim(),
            string.IsNullOrWhiteSpace(estadia.Description) ? null : estadia.Description.Trim(),
            estadia.Gallery
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => ImagenServida.Url(u, AnchoDeLaFoto)!)
                .ToList(),
            estadia.Amenities.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).ToList(),
            estadia.Specs.Where(s => !string.IsNullOrWhiteSpace(s.Label) && !string.IsNullOrWhiteSpace(s.Value)).ToList());
    }
}
