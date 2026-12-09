using System.Globalization;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// «Para ti» con un solo orden y sin rachas largas de lecciones (D-016-F1, B1): todo por fecha, de la más nueva a la más
/// vieja, y nunca más de <see cref="MaximoDeLeccionesSeguidas"/> lecciones seguidas mientras queden artículos.
/// </summary>
/// <remarks>
/// <para><b>Por qué existe.</b> Medido en la real el 2026-12-04: el almacén pagina por el orden en que sembró, y
/// <see cref="CatalogContentStream"/> reordena por la fecha editorial sólo dentro de cada página. El feed salía en 20 / 20 /
/// 6 / 3, con el orden roto entre páginas y hasta 23 lecciones seguidas (<c>A L11 A8 L23 A6</c>).</para>
///
/// <para><b>Lee el feed entero, con techo.</b> El orden y la racha son de la lista entera, no de una página: lee las páginas
/// de abajo hasta el final o hasta <see cref="Techo"/> publicaciones. Por encima del techo deja fuera las últimas que da el
/// almacén, que son las que sembró antes, y lo avisa (el composer lo escribe en el log).</para>
///
/// <para><b>El cursor es estable.</b> Lleva el instante de la primera página y el desplazamiento. Una publicación que llega
/// entre dos páginas es más nueva que ese instante y no entra hasta que se vuelve a empezar, así que no corre el
/// desplazamiento: nada se repite ni se pierde.</para>
///
/// <para><b>Sólo «Para ti» sin <c>kind</c>.</b> «Siguiendo», <c>kind=lesson</c>, <c>kind=article</c>, el detalle y
/// <see cref="CreateAsync"/> se delegan tal cual.</para>
/// </remarks>
public sealed class FeedEquilibrado : IContentStream
{
    /// <summary>Cuántas lecciones seguidas, como mucho, mientras queden artículos (D-016-F1: N = 3).</summary>
    public const int MaximoDeLeccionesSeguidas = 3;

    /// <summary>El techo de lectura si la configuración no dice otro.</summary>
    public const int TechoPorDefecto = 500;

    private const string Prefijo = "eq:";

    private readonly IContentStream _stream;
    private readonly TimeProvider _reloj;
    private readonly Action<int>? _alPasarElTecho;

    /// <summary>Sobre el stream que ya esconde las lecciones sin curso (<see cref="LeccionesConSuCurso"/>).</summary>
    /// <param name="alPasarElTecho">Se llama con el techo cuando el feed pasa de él y quedan publicaciones fuera.</param>
    public FeedEquilibrado(IContentStream stream, TimeProvider reloj, int techo = TechoPorDefecto, Action<int>? alPasarElTecho = null)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _reloj = reloj ?? throw new ArgumentNullException(nameof(reloj));
        ArgumentOutOfRangeException.ThrowIfLessThan(techo, 1);
        Techo = techo;
        _alPasarElTecho = alPasarElTecho;
    }

    /// <summary>Cuántas publicaciones lee, como mucho, para armar la lista.</summary>
    public int Techo { get; }

    /// <inheritdoc />
    public async Task<ContentStreamPage> GetFeedAsync(FeedQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Scope != FeedScope.ForYou || !string.IsNullOrWhiteSpace(query.Kind))
        {
            return await _stream.GetFeedAsync(query, cancellationToken).ConfigureAwait(false);
        }

        var (instante, desde) = LeerCursor(query.Cursor) ?? (_reloj.GetUtcNow().UtcDateTime, 0);
        var todas = await LeerTodasAsync(query, cancellationToken).ConfigureAwait(false);
        var lista = Equilibrar(todas.Where(i => i.CreatedUtc <= instante), MaximoDeLeccionesSeguidas);

        var tamano = query.PageSize <= 0 ? 20 : query.PageSize;
        var pagina = lista.Skip(desde).Take(tamano).ToList();
        var siguiente = desde + pagina.Count;
        return new ContentStreamPage(pagina, siguiente < lista.Count ? Cursor(instante, siguiente) : null);
    }

    /// <summary>
    /// Todo por fecha, de la más nueva a la más vieja (con empate, en el orden en que llegan), y nunca más de
    /// <paramref name="maximo"/> lecciones seguidas mientras quede un artículo: llegado el tope, entra el artículo siguiente.
    /// </summary>
    public static IReadOnlyList<ContentStreamItem> Equilibrar(IEnumerable<ContentStreamItem> publicaciones, int maximo)
    {
        ArgumentNullException.ThrowIfNull(publicaciones);
        var ordenadas = publicaciones.OrderByDescending(i => i.CreatedUtc).ToList();
        var lecciones = new Queue<ContentStreamItem>(ordenadas.Where(EsLeccion));
        var otras = new Queue<ContentStreamItem>(ordenadas.Where(i => !EsLeccion(i)));
        var lista = new List<ContentStreamItem>(ordenadas.Count);
        var seguidas = 0;
        while (lecciones.Count > 0 || otras.Count > 0)
        {
            var tocaLeccion = lecciones.Count > 0
                && (otras.Count == 0 || (lecciones.Peek().CreatedUtc >= otras.Peek().CreatedUtc && seguidas < maximo));
            if (tocaLeccion)
            {
                lista.Add(lecciones.Dequeue());
                seguidas++;
            }
            else
            {
                lista.Add(otras.Dequeue());
                seguidas = 0;
            }
        }

        return lista;
    }

    /// <inheritdoc />
    public Task<ContentStreamItem?> GetItemAsync(string id, CancellationToken cancellationToken = default)
        => _stream.GetItemAsync(id, cancellationToken);

    /// <inheritdoc />
    public Task<ContentStreamItem> CreateAsync(NewContentItem item, CancellationToken cancellationToken = default)
        => _stream.CreateAsync(item, cancellationToken);

    private async Task<List<ContentStreamItem>> LeerTodasAsync(FeedQuery query, CancellationToken cancellationToken)
    {
        var todas = new List<ContentStreamItem>();
        string? cursor = null;
        do
        {
            var pagina = await _stream.GetFeedAsync(
                query with { Cursor = cursor, PageSize = Techo - todas.Count },
                cancellationToken).ConfigureAwait(false);
            todas.AddRange(pagina.Items.Take(Techo - todas.Count));
            cursor = pagina.NextCursor;
        }
        while (cursor is not null && todas.Count < Techo);

        if (cursor is not null)
        {
            _alPasarElTecho?.Invoke(Techo);
        }

        return todas;
    }

    private static bool EsLeccion(ContentStreamItem item)
        => string.Equals(item.Kind, AutoresDeLasLecciones.TipoDeLaLeccion, StringComparison.OrdinalIgnoreCase);

    private static string Cursor(DateTime instante, int desde)
        => string.Create(CultureInfo.InvariantCulture, $"{Prefijo}{instante.Ticks}:{desde}");

    /// <summary>El instante y el desplazamiento de un cursor nuestro; cualquier otro empieza de nuevo.</summary>
    private static (DateTime Instante, int Desde)? LeerCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor) || !cursor.StartsWith(Prefijo, StringComparison.Ordinal))
        {
            return null;
        }

        var partes = cursor[Prefijo.Length..].Split(':');
        return partes.Length == 2
            && long.TryParse(partes[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            && ticks is > 0 and <= 3155378975999999999
            && int.TryParse(partes[1], NumberStyles.None, CultureInfo.InvariantCulture, out var desde)
                ? (new DateTime(ticks, DateTimeKind.Utc), desde)
                : null;
    }
}
