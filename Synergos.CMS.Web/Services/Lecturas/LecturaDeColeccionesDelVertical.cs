using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Una colección del miembro en la lectura genérica, con cada elemento leído del catálogo de SU vertical
/// (014-despiece-tienda, I4; genérica en 012-blogs-social, I4): la lista de deseos de la tienda, los guardados de
/// Blogs. La colección es de <see cref="IUserCollection"/>, que ya era común; sólo cambia la clave del vertical.
/// </summary>
/// <remarks>
/// <para>Lo que el catálogo ya no tiene sale con su id y sin elemento: se muestra que estaba, no se inventa.</para>
///
/// <para>Las colecciones de <see cref="IUserCollection"/> se nombran sin vertical (<c>wishlist</c>, <c>saved</c>,
/// <c>favorites</c>). Un vertical que declara las suyas lee sólo esas: cualquier otra le sale vacía, en vez de mostrar como
/// «ya no está» lo que la persona guardó en otra app. Sin declararlas, se lee la que se pida, como antes.</para>
/// </remarks>
public class LecturaDeColeccionesDelVertical : ILecturaDeColecciones
{
    private readonly IUserCollection _colecciones;
    private readonly IEnumerable<ILecturaDelCatalogo> _catalogos;
    private readonly HashSet<string>? _suyas;

    /// <summary>
    /// Las colecciones del miembro en <paramref name="vertical"/>, hidratadas con el catálogo de ese vertical.
    /// <paramref name="suyas"/> son las colecciones del vertical; nulo, cualquiera.
    /// </summary>
    public LecturaDeColeccionesDelVertical(
        string vertical,
        IUserCollection colecciones,
        IEnumerable<ILecturaDelCatalogo> catalogos,
        IEnumerable<string>? suyas = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vertical);
        Vertical = vertical.Trim().ToLowerInvariant();
        _colecciones = colecciones ?? throw new ArgumentNullException(nameof(colecciones));
        _catalogos = catalogos ?? throw new ArgumentNullException(nameof(catalogos));
        _suyas = suyas is null ? null : new HashSet<string>(suyas.Select(c => c.Trim()), StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public string Vertical { get; }

    /// <inheritdoc />
    public async Task<ColeccionDelMiembro> ColeccionAsync(
        string correo,
        string coleccion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correo);
        ArgumentException.ThrowIfNullOrWhiteSpace(coleccion);
        if (_suyas is not null && !_suyas.Contains(coleccion.Trim()))
        {
            return new ColeccionDelMiembro(coleccion, []);
        }

        var guardados = await _colecciones.GetAsync(correo, coleccion, cancellationToken).ConfigureAwait(false);
        var catalogo = _catalogos.DelVertical(Vertical);
        var elementos = catalogo is null
            ? []
            : await catalogo.ElementosAsync(guardados.Select(g => g.ItemRef).ToList(), cancellationToken).ConfigureAwait(false);

        var porId = new Dictionary<string, ElementoDelCatalogo>(StringComparer.OrdinalIgnoreCase);
        foreach (var elemento in elementos)
        {
            porId.TryAdd(elemento.Id, elemento);
        }

        return new ColeccionDelMiembro(
            Coleccion: coleccion,
            Elementos: guardados
                .Select(g => new ElementoGuardado(g.ItemRef, g.AddedAt, porId.GetValueOrDefault(g.ItemRef)))
                .ToList());
    }
}
