using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>Lo que pinta la ficha: la estadía tal como la autoró el hotelero, con las fotos ya al ancho en que se ven.</summary>
public sealed record FichaDeLaEstadia(
    string Nombre,
    string Lugar,
    string? Direccion,
    string? Descripcion,
    IReadOnlyList<string> Fotos,
    IReadOnlyList<string> Servicios,
    IReadOnlyList<StaySpec> Datos);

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
                ? Ficha(estadia)
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "La estadía {Estadia} no se pudo leer; la ficha no se pinta.", buscado);
            return null;
        }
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
