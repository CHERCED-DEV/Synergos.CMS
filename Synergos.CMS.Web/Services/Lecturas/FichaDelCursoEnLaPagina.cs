using System.Text.Json.Nodes;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Services.Listados;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Lo que pinta la página de un curso (D-001-E1): el curso tal como lo sirve el catálogo de la academia, que es el mismo
/// proveedor que lee la app, así que la página y la app no pueden decir cosas distintas.
/// </summary>
/// <param name="Precio">El precio de contado, con el texto que pinta la app; nulo si es gratis o si no se conoce.</param>
/// <param name="Gratis">Sólo si el proveedor lo declara (<see cref="CourseSummary.IsFree"/>), nunca por un precio en 0.</param>
public sealed record FichaDelCurso(
    string Id,
    string Titulo,
    string? Subtitulo,
    string? Escuela,
    string? Nivel,
    int Lecciones,
    string? Duracion,
    string? Precio,
    bool Gratis,
    string? Portada,
    string? Descripcion,
    IReadOnlyList<string> Logros,
    IReadOnlyList<ModuloDeLaFicha> Temario,
    InstructorDeLaFicha? Instructor);

/// <summary>Un módulo del temario, con sus lecciones en orden.</summary>
public sealed record ModuloDeLaFicha(string Titulo, IReadOnlyList<LeccionDeLaFicha> Lecciones);

/// <summary>Una lección del temario; <see cref="DeMuestra"/>, si se puede ver sin inscribirse.</summary>
public sealed record LeccionDeLaFicha(string Titulo, string? Duracion, bool DeMuestra);

/// <summary>Quien dicta el curso.</summary>
public sealed record InstructorDeLaFicha(string Nombre, string? Titular, string? Bio);

/// <summary>
/// La página de un curso (<c>CoursePageController</c>, D-001-E1): el curso se lee por el <c>courseSlug</c> del nodo, del
/// mismo catálogo que sirve la app de la academia, y la ficha sale en la forma que pinta la vista.
/// </summary>
/// <remarks>
/// Se degrada por AUSENCIA: sin slug, con un curso que el catálogo no tiene o con la lectura caída, la página no pinta la
/// ficha. La ficha no inventa nada: sin precio conocido no hay precio, y «Gratis» sólo si el proveedor lo declara.
/// </remarks>
public static class FichaDelCursoEnLaPagina
{
    /// <summary>El ancho al que se sirve la portada del curso en el hero.</summary>
    public const int AnchoDeLaPortada = 1600;

    /// <summary>Cuántas opiniones verificadas se muestran en la página; las demás, en la app.</summary>
    public const int OpinionesALaVista = 3;

    /// <summary>El campo de la faceta de escuela en la lectura de Educación (el descriptor de la academia).</summary>
    public const string CampoEscuela = "category";

    /// <summary>
    /// El curso con <paramref name="slug"/>, con el criterio del slug EXACTO, o null si no lo hay o la lectura falla.
    /// </summary>
    public static async Task<CourseDetail?> CursoAsync(
        ICourseCatalogProvider? cursos,
        string? slug,
        ILogger? log = null,
        CancellationToken cancellationToken = default)
    {
        var buscado = slug?.Trim();
        if (cursos is null || string.IsNullOrEmpty(buscado))
        {
            return null;
        }

        try
        {
            var curso = await cursos.GetCourseAsync(buscado, cancellationToken);
            return curso?.Course is not null && string.Equals(curso.Course.Id, buscado, StringComparison.OrdinalIgnoreCase)
                ? curso
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "El curso {Curso} no se pudo leer; la ficha no se pinta.", buscado);
            return null;
        }
    }

    /// <summary>
    /// El precio de contado con el texto que pinta la app (el mismo formateador de la API de la academia), o null si el
    /// curso es gratis o no trae un precio: un 0 que no se declaró gratis no es un precio.
    /// </summary>
    public static string? Precio(CourseSummary curso, IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(curso);
        ArgumentNullException.ThrowIfNull(precios);
        return !curso.IsFree && curso.Price > 0 ? precios.Format(curso.Price, curso.Currency) : null;
    }

    /// <summary>El curso en la forma que pinta la vista.</summary>
    public static FichaDelCurso Ficha(CourseDetail curso, IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(curso);
        var c = curso.Course;
        var temario = (curso.Modules ?? [])
            .OrderBy(m => m.Order)
            .Select(m => new ModuloDeLaFicha(
                m.Title.Trim(),
                (m.Lessons ?? [])
                    .OrderBy(l => l.Order)
                    .Where(l => !string.IsNullOrWhiteSpace(l.Title))
                    .Select(l => new LeccionDeLaFicha(l.Title.Trim(), Minutos(l.DurationMinutes), l.IsPreview))
                    .ToList()))
            .Where(m => m.Titulo.Length > 0 && m.Lecciones.Count > 0)
            .ToList();
        var instructor = curso.Instructor is { Name: { } nombre } i && !string.IsNullOrWhiteSpace(nombre)
            ? new InstructorDeLaFicha(nombre.Trim(), Texto(i.Headline), Texto(i.Bio))
            : null;

        return new FichaDelCurso(
            c.Id,
            c.Title.Trim(),
            Texto(c.Summary),
            Texto(c.Category),
            Texto(c.Level),
            // Las lecciones del temario, si las trae; si no, las que dice el curso (lo mismo que pinta la app).
            temario.Count > 0 ? temario.Sum(m => m.Lecciones.Count) : Math.Max(0, c.LessonCount),
            Minutos(c.DurationMinutes),
            Precio(c, precios),
            c.IsFree,
            Texto(c.CoverImageUrl),
            Texto(curso.Description),
            (curso.Outcomes ?? []).Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).ToList(),
            temario,
            instructor);
    }

    /// <summary>
    /// «Inscribirme»: la ficha del curso en la app de la academia, en la portada de su sitio
    /// (<c>/educacion/#/academy/curso/{id}</c>), donde están la matrícula, el pago y opinar. Sin portada, null.
    /// </summary>
    public static string? Inscripcion(string? portada, string id)
    {
        var raiz = portada?.Trim();
        if (string.IsNullOrEmpty(raiz) || raiz == "#" || string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var almohadilla = raiz.IndexOf('#', StringComparison.Ordinal);
        var sinAncla = almohadilla < 0 ? raiz : raiz[..almohadilla];
        return $"{sinAncla}#/academy/curso/{Uri.EscapeDataString(id.Trim())}";
    }

    /// <summary>
    /// Los datos estructurados de la página (<c>schema.org/Course</c>): la regla del listado de cursos
    /// (<see cref="DatosDelListado.Curso"/>: la oferta sólo con un precio conocido; gratis declarado, 0; sin precio, sin
    /// oferta), más la descripción, la página, la portada y quien lo ofrece, que es la marca del sitio y nunca un nombre
    /// escrito. Sin <c>aggregateRating</c> (D-001-E1).
    /// </summary>
    /// <param name="origen">El esquema y el host de la petición, para las URL absolutas.</param>
    /// <param name="proveedor">El nombre del sitio (su <c>siteDisplayName</c>); sin él, no se declara proveedor.</param>
    /// <param name="urlDelProveedor">La URL del sitio (su host canónico), si la tiene.</param>
    public static string DatosEstructurados(
        CourseDetail curso,
        string origen,
        string? urlDeLaPagina,
        string? proveedor,
        string? urlDelProveedor)
    {
        ArgumentNullException.ThrowIfNull(curso);
        var raiz = (origen ?? string.Empty).TrimEnd('/');
        string Absoluta(string url) => url.Contains("://", StringComparison.Ordinal) ? url : raiz + "/" + url.TrimStart('/');

        var datos = new JsonObject { ["@context"] = "https://schema.org" };
        foreach (var (clave, valor) in DatosDelListado.Curso(curso.Course).ToList())
        {
            datos[clave] = valor?.DeepClone();
        }

        if (DescripcionDeLaPagina.Plano(Texto(curso.Course.Summary) ?? curso.Description) is { Length: > 0 } descripcion)
        {
            datos["description"] = descripcion;
        }
        if (!string.IsNullOrWhiteSpace(urlDeLaPagina) && urlDeLaPagina != "#")
        {
            datos["url"] = Absoluta(urlDeLaPagina);
        }
        if (!string.IsNullOrWhiteSpace(curso.Course.CoverImageUrl))
        {
            datos["image"] = Absoluta(curso.Course.CoverImageUrl);
        }
        if (!string.IsNullOrWhiteSpace(proveedor))
        {
            var organizacion = new JsonObject { ["@type"] = "Organization", ["name"] = proveedor.Trim() };
            if (!string.IsNullOrWhiteSpace(urlDelProveedor))
            {
                organizacion["url"] = urlDelProveedor.Trim();
            }
            datos["provider"] = organizacion;
        }

        // System.Text.Json escapa «<» y «>» por defecto: el JSON no puede cerrar el <script> en el que va.
        return datos.ToJsonString();
    }

    private static string? Minutos(int minutos) => minutos > 0 ? FormatoDelListado.Duracion(minutos) : null;

    private static string? Texto(string? valor) => string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();
}
