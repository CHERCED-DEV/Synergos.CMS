using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// Una lección sale en el feed sólo si algún curso del catálogo la referencia (D-VERT-2.4b): con el catálogo del editor,
/// las 14 lecciones de la semilla quedaban en el stream sin curso, con el texto viejo y firmadas «ins-elena».
/// </summary>
public sealed class LeccionesConSuCursoTests
{
    private const string Leccion = AutoresDeLasLecciones.TipoDeLaLeccion;

    private static StubContentStream Stream()
        => new(new StubSocialGraphService(), new StubReactionService(), () => new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc));

    [Fact]
    public async Task Una_leccion_sin_curso_no_sale_ni_en_el_feed_ni_por_su_id()
    {
        var interno = Stream();
        var catalogo = new StubCourseCatalogProvider(interno);
        var referenciadas = await ReferenciadasAsync(catalogo);
        var huerfana = await interno.CreateAsync(new NewContentItem(AuthorId: "ins-elena", Body: "El patrón stub-first", MediaUrl: null, Kind: Leccion));
        var red = new LeccionesConSuCurso(interno, () => catalogo);

        var pagina = await red.GetFeedAsync(new FeedQuery(Scope: FeedScope.ForYou, Kind: Leccion, PageSize: 50));

        Assert.DoesNotContain(pagina.Items, i => i.Id == huerfana.Id);
        Assert.Equal(referenciadas.OrderBy(i => i), pagina.Items.Select(i => i.Id).OrderBy(i => i));
        Assert.Null(await red.GetItemAsync(huerfana.Id));
        Assert.NotNull(await red.GetItemAsync(referenciadas[0]));
        Assert.NotNull(await interno.GetItemAsync(huerfana.Id));
    }

    [Fact]
    public async Task Lo_que_no_es_leccion_sale_como_esta_y_sin_preguntarle_al_catalogo()
    {
        var interno = Stream();
        var preguntas = 0;
        var red = new LeccionesConSuCurso(interno, () => { preguntas++; return new StubCourseCatalogProvider(interno); });

        var pagina = await red.GetFeedAsync(new FeedQuery(Scope: FeedScope.ForYou, PageSize: 50));

        Assert.NotEmpty(pagina.Items);
        Assert.Equal(
            (await interno.GetFeedAsync(new FeedQuery(Scope: FeedScope.ForYou, PageSize: 50))).Items.Select(i => i.Id),
            pagina.Items.Select(i => i.Id));
        Assert.Equal(0, preguntas);
    }

    [Fact]
    public async Task Una_pagina_que_queda_vacia_al_esconder_sigue_con_la_siguiente()
    {
        var interno = Stream();
        var catalogo = new StubCourseCatalogProvider(interno);
        var buena = await interno.GetItemAsync((await ReferenciadasAsync(catalogo))[0]);
        var huerfana = await interno.CreateAsync(new NewContentItem(AuthorId: "ins-elena", Body: "Texto viejo", MediaUrl: null, Kind: Leccion));
        var paginas = new PaginasFijas(new ContentStreamPage([huerfana], "2"), new ContentStreamPage([buena!], null));
        var red = new LeccionesConSuCurso(paginas, () => catalogo);

        var pagina = await red.GetFeedAsync(new FeedQuery(Scope: FeedScope.ForYou, Kind: Leccion, PageSize: 1));

        Assert.Equal(buena!.Id, Assert.Single(pagina.Items).Id);
        Assert.Null(pagina.NextCursor);
    }

    [Fact]
    public void El_feed_de_la_red_esconde_las_lecciones_sin_curso()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }

        var social = File.ReadAllText(Path.Combine(dir!.FullName, "Synergos.CMS.Web", "Composers", "SeamComposer.Social.cs"));

        // Por encima va «Para ti» equilibrado (D-016-F1), que lee lo que este decorador ya dejó: sin las huérfanas. Y por
        // fuera de los dos, los nombres de los instructores, para nombrar sólo las de la página.
        Assert.Contains(
            "services.AddSingleton<IContentStream>(sp => new AutoresDeLasLecciones(\n            new FeedEquilibrado(\n                new LeccionesConSuCurso(",
            social.ReplaceLineEndings("\n"),
            StringComparison.Ordinal);
    }

    private static async Task<List<string>> ReferenciadasAsync(ICourseCatalogProvider catalogo)
    {
        var ids = new List<string>();
        foreach (var curso in (await catalogo.SearchAsync(new CourseQuery())).Courses)
        {
            ids.AddRange((await catalogo.GetCourseAsync(curso.Id))!.Modules.SelectMany(m => m.Lessons).Select(l => l.ContentItemId));
        }

        return ids;
    }

    /// <summary>Un stream que devuelve sus páginas en orden, por el cursor.</summary>
    private sealed class PaginasFijas(params ContentStreamPage[] paginas) : IContentStream
    {
        public Task<ContentStreamPage> GetFeedAsync(FeedQuery query, CancellationToken cancellationToken = default)
            => Task.FromResult(paginas[query.Cursor is null ? 0 : int.Parse(query.Cursor, System.Globalization.CultureInfo.InvariantCulture) - 1]);

        public Task<ContentStreamItem?> GetItemAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(paginas.SelectMany(p => p.Items).FirstOrDefault(i => i.Id == id));

        public Task<ContentStreamItem> CreateAsync(NewContentItem item, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
