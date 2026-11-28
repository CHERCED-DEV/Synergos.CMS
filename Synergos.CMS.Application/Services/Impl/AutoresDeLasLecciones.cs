using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// Las lecciones del feed firmadas por su instructor (D-VERT-1). Educación siembra cada lección en el stream de la red
/// con el id del instructor (<c>ins-elena</c>), y el stream sólo sabe poner nombre a los perfiles de la red: ante un id
/// que no conoce lo repite en el id, el alias y el nombre. Así salían 14 lecciones firmadas «ins-elena @ins-elena».
/// </summary>
/// <remarks>
/// <para>El nombre lo da el catálogo de cursos, que es quien sembró la lección: el mismo nombre que muestra la ficha
/// del curso, con la fuente que esté encendida (la demo o el CMS). Sólo se repone cuando el stream no lo resolvió
/// (el nombre es el id); un autor que ya tiene nombre sale como está.</para>
///
/// <para><b>El catálogo siembra y lee sus lecciones POR DEBAJO de este decorador</b>, en el stream que envuelve. Si lo
/// hiciera por encima, sembrar leería el feed, el feed le preguntaría al catálogo por el instructor, y el catálogo
/// esperaría a que terminara su propia siembra: la petición se colgaba. El catálogo se pide tarde
/// (<see cref="Func{TResult}"/>) por el orden en que se arman los dos.</para>
///
/// <para>No libera el stream que envuelve: es del contenedor, que también se lo da al catálogo.</para>
/// </remarks>
public sealed class AutoresDeLasLecciones : IContentStream
{
    /// <summary>El tipo de las lecciones en el stream.</summary>
    public const string TipoDeLaLeccion = "lesson";

    private readonly IContentStream _stream;
    private readonly Func<ICourseCatalogProvider> _catalogo;

    /// <summary>Sobre el stream de la red y el catálogo de cursos.</summary>
    public AutoresDeLasLecciones(IContentStream stream, Func<ICourseCatalogProvider> catalogo)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _catalogo = catalogo ?? throw new ArgumentNullException(nameof(catalogo));
    }

    /// <inheritdoc />
    public async Task<ContentStreamPage> GetFeedAsync(FeedQuery query, CancellationToken cancellationToken = default)
    {
        var pagina = await _stream.GetFeedAsync(query, cancellationToken).ConfigureAwait(false);
        if (!pagina.Items.Any(SinNombre))
        {
            return pagina;
        }

        var nombres = new Dictionary<string, string?>(StringComparer.Ordinal);
        var items = new List<ContentStreamItem>(pagina.Items.Count);
        foreach (var item in pagina.Items)
        {
            items.Add(await ConSuInstructorAsync(item, nombres, cancellationToken).ConfigureAwait(false));
        }

        return pagina with { Items = items };
    }

    /// <inheritdoc />
    public async Task<ContentStreamItem?> GetItemAsync(string id, CancellationToken cancellationToken = default)
    {
        var item = await _stream.GetItemAsync(id, cancellationToken).ConfigureAwait(false);
        return item is null
            ? item
            : await ConSuInstructorAsync(item, new Dictionary<string, string?>(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<ContentStreamItem> CreateAsync(NewContentItem item, CancellationToken cancellationToken = default)
        => _stream.CreateAsync(item, cancellationToken);

    /// <summary>Una lección cuyo autor el stream no supo nombrar: su nombre es su id.</summary>
    private static bool SinNombre(ContentStreamItem item)
        => string.Equals(item.Kind, TipoDeLaLeccion, StringComparison.OrdinalIgnoreCase)
           && string.Equals(item.Author.DisplayName, item.Author.Id, StringComparison.Ordinal);

    private async Task<ContentStreamItem> ConSuInstructorAsync(
        ContentStreamItem item,
        Dictionary<string, string?> nombres,
        CancellationToken cancellationToken)
    {
        if (!SinNombre(item))
        {
            return item;
        }

        var id = item.Author.Id;
        if (!nombres.TryGetValue(id, out var nombre))
        {
            nombre = await NombreDelInstructorAsync(id, cancellationToken).ConfigureAwait(false);
            nombres[id] = nombre;
        }

        return nombre is null ? item : item with { Author = item.Author with { DisplayName = nombre } };
    }

    private async Task<string?> NombreDelInstructorAsync(string instructorId, CancellationToken cancellationToken)
    {
        var suyos = await _catalogo().GetForInstructorAsync(instructorId, cancellationToken).ConfigureAwait(false);
        return suyos.Courses
            .Select(c => c.Course.InstructorName)
            .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))?.Trim();
    }
}
