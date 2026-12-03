using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Los guardados de Blogs en la lectura genérica (012-blogs-social, I4): <c>api/lecturas/blogs/colecciones/saved</c>, la
/// colección que escribe la app (<c>BlogsController</c>) y siembra la demo, con cada publicación leída de la red.
/// </summary>
/// <remarks>
/// Sólo lee la suya, <see cref="Guardados"/> (D-VERT-3.1b): las colecciones se nombran sin vertical, y sin esto la lectura
/// de Blogs devolvía, como «ya no está», lo que la persona guardó en otra app.
/// </remarks>
public sealed class LecturaDeColeccionesDeBlogs : LecturaDeColeccionesDelVertical
{
    /// <summary>La colección de los guardados: la que escribe la app y lee esta lectura (la demo de la red siembra la misma).</summary>
    public const string Guardados = "saved";

    /// <summary>Sobre las colecciones del miembro y la red de Blogs.</summary>
    public LecturaDeColeccionesDeBlogs(IUserCollection colecciones, IEnumerable<ILecturaDelCatalogo> catalogos)
        : base(CatalogoDeBlogs.Vertical, colecciones, catalogos, [Guardados])
    {
    }
}
