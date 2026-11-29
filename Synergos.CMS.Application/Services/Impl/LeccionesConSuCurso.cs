using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// Una lección sale en el feed sólo si algún curso del catálogo la referencia (D-VERT-2.4b).
/// </summary>
/// <remarks>
/// <para><b>Por qué existe.</b> Educación siembra cada lección en el stream de la red, y el feed de Blogs las muestra. Cuando
/// el texto de una lección cambia —o el catálogo pasa de la demo al contenido del editor—, el curso siembra un ítem nuevo y
/// el viejo queda en el stream sin curso que lo nombre: salía en el feed con su texto viejo y firmado con un id que el
/// catálogo ya no conoce.</para>
///
/// <para><b>Esconde, no borra</b>: el ítem sigue en el almacén, y si el catálogo vuelve a referenciarlo (volver a la demo,
/// por ejemplo) vuelve a salir. Sólo toca las lecciones; los artículos y las publicaciones de la red salen como están.</para>
///
/// <para>Va por encima del stream donde el catálogo siembra, por lo mismo que <see cref="AutoresDeLasLecciones"/>: si el
/// catálogo sembrara por aquí, sembrar le preguntaría al catálogo, que espera a que termine su propia siembra.</para>
/// </remarks>
public sealed class LeccionesConSuCurso : IContentStream
{
    /// <summary>Cuántas páginas seguidas se leen, como mucho, buscando una que no quede vacía al esconder.</summary>
    internal const int PaginasPorLectura = 10;

    private readonly IContentStream _stream;
    private readonly Func<ICourseCatalogProvider> _catalogo;

    /// <summary>Sobre el stream de la red y el catálogo de cursos, que se pide tarde por el orden en que se arman.</summary>
    public LeccionesConSuCurso(IContentStream stream, Func<ICourseCatalogProvider> catalogo)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _catalogo = catalogo ?? throw new ArgumentNullException(nameof(catalogo));
    }

    /// <inheritdoc />
    public async Task<ContentStreamPage> GetFeedAsync(FeedQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var pagina = await _stream.GetFeedAsync(query, cancellationToken).ConfigureAwait(false);
        if (!pagina.Items.Any(EsLeccion))
        {
            return pagina;
        }

        var referenciadas = await ReferenciadasAsync(cancellationToken).ConfigureAwait(false);
        var quedan = pagina.Items.Where(i => !EsLeccion(i) || referenciadas.Contains(i.Id)).ToList();

        // Una página que queda vacía al esconder no es el final del feed: se sigue leyendo, con techo.
        for (var leidas = 1; quedan.Count == 0 && pagina.NextCursor is not null && leidas < PaginasPorLectura; leidas++)
        {
            pagina = await _stream.GetFeedAsync(query with { Cursor = pagina.NextCursor }, cancellationToken).ConfigureAwait(false);
            quedan = pagina.Items.Where(i => !EsLeccion(i) || referenciadas.Contains(i.Id)).ToList();
        }

        return pagina with { Items = quedan };
    }

    /// <inheritdoc />
    public async Task<ContentStreamItem?> GetItemAsync(string id, CancellationToken cancellationToken = default)
    {
        var item = await _stream.GetItemAsync(id, cancellationToken).ConfigureAwait(false);
        if (item is null || !EsLeccion(item))
        {
            return item;
        }

        return (await ReferenciadasAsync(cancellationToken).ConfigureAwait(false)).Contains(item.Id) ? item : null;
    }

    /// <inheritdoc />
    public Task<ContentStreamItem> CreateAsync(NewContentItem item, CancellationToken cancellationToken = default)
        => _stream.CreateAsync(item, cancellationToken);

    private static bool EsLeccion(ContentStreamItem item)
        => string.Equals(item.Kind, AutoresDeLasLecciones.TipoDeLaLeccion, StringComparison.OrdinalIgnoreCase);

    /// <summary>Los ids de las lecciones que referencia algún curso del catálogo, con la fuente que esté encendida.</summary>
    private async Task<HashSet<string>> ReferenciadasAsync(CancellationToken cancellationToken)
    {
        var catalogo = _catalogo();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var cursos = await catalogo.SearchAsync(new CourseQuery(), cancellationToken).ConfigureAwait(false);
        foreach (var curso in cursos.Courses)
        {
            var ficha = await catalogo.GetCourseAsync(curso.Id, cancellationToken).ConfigureAwait(false);
            foreach (var leccion in ficha?.Modules.SelectMany(m => m.Lessons) ?? [])
            {
                if (!string.IsNullOrWhiteSpace(leccion.ContentItemId))
                {
                    ids.Add(leccion.ContentItemId);
                }
            }
        }

        return ids;
    }
}
