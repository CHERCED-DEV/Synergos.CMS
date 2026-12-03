using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Los guardados de Propiedades en la lectura genérica (D-VERT-3.1b): <c>api/lecturas/propiedades/colecciones/favorites</c>
/// es la misma colección que marca y lista la app (<c>RealtyController</c>), con cada inmueble leído del catálogo de
/// Propiedades, el mismo del listado.
/// </summary>
/// <remarks>
/// Sólo lee la suya, <see cref="Favoritos"/>: las búsquedas guardadas viven en otra colección del mismo seam y no son
/// inmuebles, y las colecciones de las otras apps no son de este catálogo.
/// </remarks>
public sealed class LecturaDeColeccionesDePropiedades : LecturaDeColeccionesDelVertical
{
    /// <summary>La colección de los inmuebles guardados: la que escribe la app y la que lee esta lectura.</summary>
    public const string Favoritos = "favorites";

    /// <summary>Sobre las colecciones del miembro y el catálogo de Propiedades.</summary>
    public LecturaDeColeccionesDePropiedades(IUserCollection colecciones, IEnumerable<ILecturaDelCatalogo> catalogos)
        : base(CatalogoDePropiedades.Vertical, colecciones, catalogos, [Favoritos])
    {
    }
}
