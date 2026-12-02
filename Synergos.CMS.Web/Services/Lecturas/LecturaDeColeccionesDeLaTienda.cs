using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Una colección del miembro en la tienda (la lista de deseos) en la lectura genérica (014-despiece-tienda, I4), con
/// cada producto leído del catálogo de la tienda, el mismo del listado. <c>GET api/shop/wishlist</c>, que sigue como
/// interina, los leía de otra fuente (<see cref="IShopQuery"/>). Es la colección genérica con la clave de la tienda
/// (012-blogs-social, I4).
/// </summary>
/// <remarks>
/// Sólo lee la suya, <see cref="Deseos"/> (D-VERT-3.1b): las colecciones se nombran sin vertical y una lectura no mezcla
/// verticales. Las listas con nombre propio de la tienda siguen por <c>api/shop/wishlist?collection=</c>.
/// </remarks>
public sealed class LecturaDeColeccionesDeLaTienda : LecturaDeColeccionesDelVertical
{
    /// <summary>La lista de deseos: la colección que escribe la tienda por defecto y la que lee esta lectura.</summary>
    public const string Deseos = "wishlist";

    /// <summary>Sobre las colecciones del miembro y el catálogo de la tienda.</summary>
    public LecturaDeColeccionesDeLaTienda(IUserCollection colecciones, IEnumerable<ILecturaDelCatalogo> catalogos)
        : base(CatalogoDeLaTienda.Vertical, colecciones, catalogos, [Deseos])
    {
    }
}
