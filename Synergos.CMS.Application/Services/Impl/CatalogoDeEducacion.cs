using System.Globalization;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// Los cursos en las lecturas genéricas (D-VERT-3, tanda 2): <c>api/lecturas/educacion/…</c> lista lo que lista el
/// catálogo de la academia, con el mismo descriptor, y la ficha es la del curso con sus planes.
/// </summary>
/// <remarks>
/// <para><b>Sobre la fachada</b>, como Eventos: el catálogo suma lo que publicó el instructor.</para>
///
/// <para><b>El nivel, con UNA regla.</b> El catálogo guarda <c>Principiante|Intermedio|Avanzado</c> y la API de la app
/// habla <c>beginner|intermediate|advanced</c>; <see cref="NivelDelCatalogo"/> traduce, y la usan la API de la academia y
/// esta lectura (016 la escribió en la novena vuelta; vive aquí para que las dos la compartan).</para>
///
/// <para><b>Sin estrellas</b>: el curso trae un promedio pero no cuántas opiniones lo forman, y una estrella sin las
/// opiniones detrás es un dato inventado. Las opiniones de los cursos son otra lectura.</para>
/// </remarks>
public static class CatalogoDeEducacion
{
    /// <summary>La clave de Educación en <c>api/lecturas/{vertical}</c>.</summary>
    public const string Vertical = "educacion";

    /// <summary>El campo de la faceta de nivel en el descriptor de la academia.</summary>
    public const string CampoNivel = "level";

    /// <summary>
    /// El nivel en el vocabulario del catálogo (D-VERT-1): <c>advanced</c> o <c>avanzado</c> son <c>Avanzado</c>, y así con
    /// los otros dos. Sin nivel, nulo; uno desconocido pasa tal cual y no encuentra nada.
    /// </summary>
    public static string? NivelDelCatalogo(string? nivel)
    {
        if (string.IsNullOrWhiteSpace(nivel))
        {
            return null;
        }

        var limpio = nivel.Trim();
        return limpio.ToLowerInvariant() switch
        {
            "advanced" or "avanzado" => "Avanzado",
            "intermediate" or "intermedio" => "Intermedio",
            "beginner" or "principiante" => "Principiante",
            _ => limpio,
        };
    }

    /// <summary>Los cursos de la academia como lectura genérica.</summary>
    public static ILecturaDelCatalogo Lectura(ICourseCatalogProvider cursos, CatalogSettings ajustes, IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(cursos);
        ArgumentNullException.ThrowIfNull(ajustes);
        ArgumentNullException.ThrowIfNull(precios);
        return new ConElNivelDelCatalogo(new LecturaDelCatalogo<CourseSummary>(
            Vertical,
            new FuenteDeLaFachada<CourseSummary>(async ct =>
                (await cursos.SearchAsync(new CourseQuery(), ct).ConfigureAwait(false)).Courses),
            new InMemoryCatalogIndex<CourseSummary>(StubCourseCatalogProvider.Descriptor, ajustes),
            Proyeccion(precios),
            ajustes.MaxTake,
            async (id, ct) => await cursos.GetCourseAsync(id, ct).ConfigureAwait(false) is { } curso
                ? new FichaDelCatalogo(
                    Elemento(curso.Course, precios),
                    curso.Description ?? string.Empty,
                    Imagenes(curso.Course),
                    (curso.Plans ?? [])
                        .Select(p => new OpcionDelElemento(p.Code, p.Label, new Precio(p.Total, p.Currency, precios.Format(p.Total, p.Currency)), null))
                        .ToList(),
                    [])
                : null));
    }

    /// <summary>Un curso en la forma neutra: la escuela, el nivel, el instructor, sus lecciones y su precio.</summary>
    internal static ProyeccionDelCatalogo<CourseSummary> Proyeccion(IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(precios);
        return new ProyeccionDelCatalogo<CourseSummary>(
            Id: c => c.Id,
            Elemento: c => Elemento(c, precios),
            Ficha: c => new FichaDelCatalogo(Elemento(c, precios), c.Summary, Imagenes(c), [], []));
    }

    private static ElementoDelCatalogo Elemento(CourseSummary c, IPriceFormatter precios)
    {
        var atributos = new Dictionary<string, string>(StringComparer.Ordinal);
        Poner(atributos, "categoria", c.Category);
        Poner(atributos, "nivel", c.Level);
        Poner(atributos, "instructor", c.InstructorName);
        Poner(atributos, "resumen", c.Summary);
        Contar(atributos, "lecciones", c.LessonCount);
        Contar(atributos, "minutos", c.DurationMinutes);
        if (c.IsFree)
        {
            atributos["gratis"] = "si";
        }

        return new ElementoDelCatalogo(
            Id: c.Id,
            Titulo: c.Title,
            Imagen: string.IsNullOrWhiteSpace(c.CoverImageUrl) ? null : c.CoverImageUrl,
            Precio: !c.IsFree && c.Price > 0 ? new Precio(c.Price, c.Currency, precios.Format(c.Price, c.Currency)) : null,
            PrecioAntes: null,
            Calificacion: null,
            Disponibles: null,
            Atributos: atributos,
            // La página del curso, sólo si la tiene (D-001-E1): la del coursePage del editor.
            Url: string.IsNullOrWhiteSpace(c.Url) ? null : c.Url);
    }

    private static IReadOnlyList<string> Imagenes(CourseSummary c)
        => string.IsNullOrWhiteSpace(c.CoverImageUrl) ? [] : [c.CoverImageUrl];

    private static void Poner(Dictionary<string, string> atributos, string clave, string? valor)
    {
        if (!string.IsNullOrWhiteSpace(valor))
        {
            atributos[clave] = valor.Trim();
        }
    }

    private static void Contar(Dictionary<string, string> atributos, string clave, int valor)
    {
        if (valor > 0)
        {
            atributos[clave] = valor.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// La lectura con el filtro de nivel traducido por <see cref="NivelDelCatalogo"/>: <c>?filtro.level=advanced</c> casa
    /// los cursos <c>Avanzado</c>, como en la API de la academia. Lo demás pasa tal cual.
    /// </summary>
    private sealed class ConElNivelDelCatalogo(ILecturaDelCatalogo lectura) : ILecturaDelCatalogo
    {
        public string Vertical => lectura.Vertical;

        public Task<ListadoDelCatalogo> ListarAsync(ConsultaDelCatalogo consulta, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(consulta);
            var filtros = consulta.Filtros.ToDictionary(
                f => f.Key,
                f => string.Equals(f.Key, CampoNivel, StringComparison.OrdinalIgnoreCase)
                    ? (IReadOnlyList<string>)f.Value.Select(v => NivelDelCatalogo(v) ?? v).ToList()
                    : f.Value,
                StringComparer.OrdinalIgnoreCase);
            return lectura.ListarAsync(consulta with { Filtros = filtros }, cancellationToken);
        }

        public Task<FichaDelCatalogo?> FichaAsync(string id, CancellationToken cancellationToken = default)
            => lectura.FichaAsync(id, cancellationToken);

        public Task<IReadOnlyList<ElementoDelCatalogo>> ElementosAsync(
            IReadOnlyList<string> ids,
            CancellationToken cancellationToken = default)
            => lectura.ElementosAsync(ids, cancellationToken);
    }
}
