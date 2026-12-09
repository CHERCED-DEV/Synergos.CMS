namespace Synergos.CMS.Application.Configuration;

/// <summary>
/// «Para ti» equilibrado (D-016-F1, B1) — sección <c>Synergos:Blogs:FeedEquilibrado</c>.
/// </summary>
public sealed class FeedEquilibradoSettings
{
    /// <summary>La sección de configuración.</summary>
    public const string Seccion = "Synergos:Blogs:FeedEquilibrado";

    /// <summary>
    /// Cuántas publicaciones se leen, como mucho, para armar «Para ti». Por encima quedan fuera las que el almacén sembró
    /// antes, con un aviso en el log. Hoy son 63 en el almacén de la real.
    /// </summary>
    public int Techo { get; init; } = Services.Impl.FeedEquilibrado.TechoPorDefecto;
}
