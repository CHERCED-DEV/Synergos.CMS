using System.Text.Json;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Academy;

/// <summary>
/// Las opiniones de los cursos, con UNA regla para la app y para la lectura genérica (D-VERT-3.1b, decisión A): opina
/// quien tiene una matrícula activa en el curso, una opinión por estudiante y curso (la segunda edita la primera), y la
/// calificación del curso es el promedio de las verificadas; sin ninguna, no hay calificación.
/// </summary>
/// <remarks>
/// <para>Se guardan en <see cref="IJsonEntityStore"/>, un documento por curso con sus opiniones dentro, como las de la
/// tienda (<c>FileSystemCatalogSocialProof</c>).</para>
///
/// <para><b>Quien opina sale de la sesión</b>: la clave del miembro decide cuál es «la suya» y el correo decide la
/// matrícula, como en «Mis cursos» (<see cref="MatriculasDelEstudiante"/>). Lo que se publica es su nombre visible, nunca
/// el correo.</para>
/// </remarks>
public sealed class ResenasDeCursos : IDisposable
{
    /// <summary>El largo máximo del título.</summary>
    public const int MaximoDelTitulo = 120;

    /// <summary>El largo máximo del texto.</summary>
    public const int MaximoDelTexto = 2000;

    /// <summary>Por qué no opina quien no está matriculado.</summary>
    public const string SinMatricula = "Sólo quien está matriculado en este curso puede opinar.";

    /// <summary>Cómo sale quien opina si su nombre visible no sirve (vacío o un correo).</summary>
    public const string AutorSinNombre = "Estudiante";

    /// <summary>La familia del almacén.</summary>
    internal const string Familia = "course-reviews";

    /// <summary>Lo que un curso califica además de la nota.</summary>
    public static readonly IReadOnlyList<CriterioDeUnCurso> Criterios =
    [
        new("claridad", "Claridad"),
        new("utilidad", "Utilidad"),
        new("ritmo", "Ritmo"),
    ];

    private readonly IJsonEntityStore _almacen;
    private readonly MatriculasDelEstudiante _matriculas;
    private readonly TimeProvider _reloj;
    private readonly TimeZoneInfo _zona;
    private readonly SemaphoreSlim _escritura = new(1, 1);

    /// <summary>Sobre el almacén genérico y las matrículas de quien estudia; el día es el del sitio.</summary>
    public ResenasDeCursos(
        IJsonEntityStore almacen,
        MatriculasDelEstudiante matriculas,
        TimeProvider? reloj = null,
        TimeZoneInfo? zona = null)
    {
        _almacen = almacen ?? throw new ArgumentNullException(nameof(almacen));
        _matriculas = matriculas ?? throw new ArgumentNullException(nameof(matriculas));
        _reloj = reloj ?? TimeProvider.System;
        _zona = zona ?? TimeZoneInfo.Utc;
    }

    /// <inheritdoc />
    public void Dispose() => _escritura.Dispose();

    /// <summary>Si quien tiene la sesión puede opinar del curso: tiene en él una matrícula activa.</summary>
    public async Task<bool> PuedeResenarAsync(IMemberAccessGate sesion, string cursoId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        if (sesion.CurrentMemberKey is null || string.IsNullOrWhiteSpace(cursoId))
        {
            return false;
        }

        var activas = await _matriculas.ActivasAsync(sesion, cancellationToken).ConfigureAwait(false);
        return activas.Any(m => string.Equals(m.CourseId, cursoId.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Por qué el borrador no se acepta, o nulo si se acepta.</summary>
    public static string? MotivoParaRechazar(BorradorDeResena? borrador)
    {
        if (borrador is null)
        {
            return "Falta la opinión.";
        }

        if (borrador.Calificacion is < 1 or > 5)
        {
            return "La calificación va de 1 a 5.";
        }

        var texto = borrador.Texto?.Trim() ?? string.Empty;
        if (texto.Length == 0)
        {
            return "La opinión necesita un texto.";
        }

        if (texto.Length > MaximoDelTexto)
        {
            return $"El texto admite hasta {MaximoDelTexto} caracteres.";
        }

        if ((borrador.Titulo?.Trim() ?? string.Empty).Length > MaximoDelTitulo)
        {
            return $"El título admite hasta {MaximoDelTitulo} caracteres.";
        }

        foreach (var (criterio, nota) in borrador.Criterios ?? new Dictionary<string, int>())
        {
            if (!Criterios.Any(c => string.Equals(c.Id, criterio?.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return "Un curso se califica por claridad, utilidad y ritmo.";
            }

            if (nota is < 1 or > 5)
            {
                return "Cada criterio va de 1 a 5.";
            }
        }

        return null;
    }

    /// <summary>
    /// Escribe la opinión de quien tiene la sesión sobre el curso <paramref name="cursoId"/> (ya resuelto en el
    /// catálogo). Si ya tenía una, la edita.
    /// </summary>
    public async Task<EscrituraDeLaResena> EscribirAsync(
        IMemberAccessGate sesion,
        string cursoId,
        BorradorDeResena? borrador,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        if (MatriculasDelEstudiante.Estudiante(sesion) is null || sesion.CurrentMemberKey is not Guid autor)
        {
            return new(ResultadoDeLaResena.SinSesion, "Inicia sesión para opinar.");
        }

        if (MotivoParaRechazar(borrador) is { } motivo)
        {
            return new(ResultadoDeLaResena.Rechazada, motivo);
        }

        if (!await PuedeResenarAsync(sesion, cursoId, cancellationToken).ConfigureAwait(false))
        {
            return new(ResultadoDeLaResena.SinMatricula, SinMatricula);
        }

        var curso = cursoId.Trim();
        await _escritura.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var actuales = await DelCursoAsync(curso, cancellationToken).ConfigureAwait(false);
            var anterior = actuales.FirstOrDefault(r => r.AutorKey == autor);
            var resena = new ResenaDeCurso(
                Id: anterior?.Id ?? Guid.NewGuid().ToString("N"),
                CursoId: curso,
                AutorKey: autor,
                Autor: NombreVisible(sesion),
                Calificacion: borrador!.Calificacion,
                Titulo: borrador.Titulo?.Trim() ?? string.Empty,
                Texto: borrador.Texto!.Trim(),
                Criterios: (borrador.Criterios ?? new Dictionary<string, int>())
                    .ToDictionary(c => c.Key.Trim().ToLowerInvariant(), c => c.Value),
                Fecha: DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_reloj.GetUtcNow(), _zona).DateTime),
                Verificada: true);

            var siguientes = actuales.Where(r => r.AutorKey != autor).Append(resena).ToList();
            await _almacen.WriteAsync(Familia, curso, JsonSerializer.Serialize(siguientes), cancellationToken).ConfigureAwait(false);
            return new(anterior is null ? ResultadoDeLaResena.Creada : ResultadoDeLaResena.Editada, null);
        }
        finally
        {
            _escritura.Release();
        }
    }

    /// <summary>Las opiniones del curso, de la más reciente a la más antigua.</summary>
    public async Task<IReadOnlyList<ResenaDeCurso>> DelCursoAsync(string cursoId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(cursoId))
        {
            return [];
        }

        var documento = await _almacen.ReadAsync(Familia, cursoId.Trim(), cancellationToken).ConfigureAwait(false);
        return Leer(documento)
            .Where(r => string.Equals(r.CursoId, cursoId.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Fecha)
            .ToList();
    }

    /// <summary>La calificación de cada curso que tiene opiniones verificadas.</summary>
    public async Task<IReadOnlyDictionary<string, Calificacion>> CalificacionesAsync(CancellationToken cancellationToken = default)
    {
        var documentos = await _almacen.ListAsync(Familia, cancellationToken).ConfigureAwait(false);
        var calificaciones = new Dictionary<string, Calificacion>(StringComparer.OrdinalIgnoreCase);
        foreach (var curso in documentos.SelectMany(Leer).GroupBy(r => r.CursoId, StringComparer.OrdinalIgnoreCase))
        {
            if (CalificacionDe(curso) is { } calificacion)
            {
                calificaciones[curso.Key] = calificacion;
            }
        }

        return calificaciones;
    }

    /// <summary>El promedio de las opiniones verificadas, con un decimal, y cuántas son; sin ninguna, nulo.</summary>
    public static Calificacion? CalificacionDe(IEnumerable<ResenaDeCurso> resenas)
    {
        var verificadas = resenas.Where(r => r.Verificada).ToList();
        return verificadas.Count == 0
            ? null
            : new Calificacion(
                Math.Round(verificadas.Average(r => r.Calificacion), 1, MidpointRounding.AwayFromZero),
                verificadas.Count);
    }

    /// <summary>
    /// El resumen de las opiniones verificadas de un curso, o nulo sin ninguna: ni 0 ni una nota sembrada (T115). Lleva
    /// los tres criterios, siempre; el que nadie calificó va sin puntaje, ausente y no 0 (D-VERT-3.1c). Lo leen la ficha
    /// de la app y la página del curso (D-001-E1), así que las dos dicen lo mismo.
    /// </summary>
    public static ResumenDeOpiniones? Resumen(IEnumerable<ResenaDeCurso> opiniones)
    {
        ArgumentNullException.ThrowIfNull(opiniones);
        var verificadas = opiniones.Where(r => r.Verificada).ToList();
        if (CalificacionDe(verificadas) is not { } calificacion)
        {
            return null;
        }

        return new ResumenDeOpiniones(
            calificacion,
            Enumerable.Range(1, 5).Reverse()
                .Select(estrellas => new BarraDeOpiniones(estrellas, verificadas.Count(r => r.Calificacion == estrellas)))
                .ToList(),
            Criterios
                .Select(c => (Criterio: c, Notas: verificadas
                    .Where(r => r.Criterios.ContainsKey(c.Id))
                    .Select(r => r.Criterios[c.Id])
                    .ToList()))
                .Select(x => new PuntajeDelCriterio(
                    x.Criterio,
                    x.Notas.Count == 0 ? null : Math.Round(x.Notas.Average(), 1, MidpointRounding.AwayFromZero)))
                .ToList());
    }

    /// <summary>El nombre con que sale quien opina: el visible de la sesión, nunca un correo.</summary>
    public static string NombreVisible(IMemberAccessGate sesion)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        var nombre = sesion.CurrentMemberDisplayName?.Trim() ?? string.Empty;
        return nombre.Length == 0 || nombre.Contains('@', StringComparison.Ordinal) ? AutorSinNombre : nombre;
    }

    private static IReadOnlyList<ResenaDeCurso> Leer(string? documento)
    {
        if (string.IsNullOrWhiteSpace(documento))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<ResenaDeCurso>>(documento) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary>Un criterio que califica un curso.</summary>
public sealed record CriterioDeUnCurso(string Id, string Etiqueta);

/// <summary>El resumen de las opiniones verificadas: la calificación, cuántas dieron cada nota y los tres criterios.</summary>
public sealed record ResumenDeOpiniones(
    Calificacion Calificacion,
    IReadOnlyList<BarraDeOpiniones> Distribucion,
    IReadOnlyList<PuntajeDelCriterio> Criterios);

/// <summary>Cuántas opiniones dieron <see cref="Estrellas"/> estrellas.</summary>
public sealed record BarraDeOpiniones(int Estrellas, int Cantidad);

/// <summary>El promedio de un criterio entre las opiniones que lo calificaron; sin ninguna, nulo.</summary>
public sealed record PuntajeDelCriterio(CriterioDeUnCurso Criterio, double? Puntaje);

/// <summary>Lo que escribe quien opina. Quién es y cuándo lo pone el servidor.</summary>
public sealed record BorradorDeResena(
    int Calificacion,
    string? Titulo,
    string? Texto,
    IReadOnlyDictionary<string, int>? Criterios);

/// <summary>
/// Una opinión de un curso como se guarda. <see cref="AutorKey"/> es la clave del miembro y no se publica;
/// <see cref="Verificada"/>: la escribió alguien con una matrícula activa en el curso.
/// </summary>
public sealed record ResenaDeCurso(
    string Id,
    string CursoId,
    Guid AutorKey,
    string Autor,
    int Calificacion,
    string Titulo,
    string Texto,
    IReadOnlyDictionary<string, int> Criterios,
    DateOnly Fecha,
    bool Verificada);

/// <summary>Cómo terminó la escritura de una opinión.</summary>
public enum ResultadoDeLaResena
{
    /// <summary>Sin sesión, o sin correo o clave en ella.</summary>
    SinSesion,

    /// <summary>El borrador no se acepta.</summary>
    Rechazada,

    /// <summary>Quien escribe no tiene una matrícula activa en el curso.</summary>
    SinMatricula,

    /// <summary>Era su primera opinión del curso.</summary>
    Creada,

    /// <summary>Ya tenía una y la editó.</summary>
    Editada,
}

/// <summary>El resultado de escribir una opinión y, si no se escribió, por qué.</summary>
public sealed record EscrituraDeLaResena(ResultadoDeLaResena Resultado, string? Motivo);
