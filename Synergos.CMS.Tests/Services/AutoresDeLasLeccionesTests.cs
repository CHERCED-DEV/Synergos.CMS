using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// Las lecciones del feed de Blogs salen firmadas por su instructor (D-VERT-1): Educación las siembra con el id
/// (<c>ins-elena</c>) y el stream lo repetía en el nombre.
/// </summary>
public sealed class AutoresDeLasLeccionesTests
{
    private static StubContentStream Stream()
        => new(new StubSocialGraphService(), new StubReactionService(), () => new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc));

    [Fact]
    public async Task Las_lecciones_del_feed_salen_con_el_nombre_de_su_instructor_y_no_con_su_id()
    {
        // Como en el composer: el catálogo siembra y lee por DEBAJO del decorador, y las lecciones ya están en el stream
        // (un arranque con el store lleno). Sobre el decorador, la siembra le preguntaba al catálogo por el instructor y
        // la petición se colgaba: el plazo lo vuelve un rojo.
        var interno = Stream();
        var catalogo = new StubCourseCatalogProvider(interno);
        await catalogo.SearchAsync(new CourseQuery());
        var red = new AutoresDeLasLecciones(interno, () => catalogo);

        var feed = red.GetFeedAsync(new FeedQuery(Scope: FeedScope.ForYou, Kind: AutoresDeLasLecciones.TipoDeLaLeccion, PageSize: 50));
        var busqueda = catalogo.SearchAsync(new CourseQuery());
        var ambas = Task.WhenAll(feed, busqueda);
        Assert.Same(ambas, await Task.WhenAny(ambas, Task.Delay(TimeSpan.FromSeconds(10))));
        var pagina = await feed;

        Assert.NotEmpty(pagina.Items);
        Assert.All(pagina.Items, i => Assert.NotEqual(i.Author.Id, i.Author.DisplayName));
        Assert.Contains(pagina.Items, i => i.Author.Id == "ins-elena" && i.Author.DisplayName == "Elena Restrepo");

        var una = await red.GetItemAsync(pagina.Items[0].Id);
        Assert.Equal(pagina.Items[0].Author.DisplayName, una!.Author.DisplayName);
    }

    [Fact]
    public async Task Un_autor_que_ya_tiene_nombre_y_lo_que_no_es_leccion_salen_como_estan()
    {
        var interno = Stream();
        var preguntas = 0;
        var red = new AutoresDeLasLecciones(interno, () => { preguntas++; return new StubCourseCatalogProvider(interno); });

        var pagina = await red.GetFeedAsync(new FeedQuery(Scope: FeedScope.ForYou, PageSize: 50));

        Assert.NotEmpty(pagina.Items);
        Assert.DoesNotContain(pagina.Items, i => i.Kind == AutoresDeLasLecciones.TipoDeLaLeccion);
        Assert.Equal(0, preguntas);
        Assert.Equal(
            (await interno.GetFeedAsync(new FeedQuery(Scope: FeedScope.ForYou, PageSize: 50))).Items.Select(i => i.Author.DisplayName),
            pagina.Items.Select(i => i.Author.DisplayName));
    }

    [Fact]
    public async Task Un_instructor_que_el_catalogo_no_conoce_deja_la_leccion_como_estaba()
    {
        var interno = Stream();
        await interno.CreateAsync(new NewContentItem(AuthorId: "ins-nadie", Body: "Una lección", MediaUrl: null, Kind: AutoresDeLasLecciones.TipoDeLaLeccion));
        var red = new AutoresDeLasLecciones(interno, () => new StubCourseCatalogProvider(Stream()));

        var pagina = await red.GetFeedAsync(new FeedQuery(Scope: FeedScope.ForYou, Kind: AutoresDeLasLecciones.TipoDeLaLeccion, PageSize: 50));

        Assert.Equal("ins-nadie", Assert.Single(pagina.Items).Author.DisplayName);
    }

    [Fact]
    public void Los_catalogos_de_cursos_siembran_por_debajo_del_decorador()
    {
        // Por encima, la siembra le preguntaría al catálogo, que espera a que termine su siembra: la petición se colgaba.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }

        var academia = File.ReadAllText(Path.Combine(dir!.FullName, "Synergos.CMS.Web", "Composers", "SeamComposer.Academy.cs"));

        Assert.Equal(2, academia.Split("sp.GetRequiredService<StreamSinRetirados>()").Length - 1);
        Assert.DoesNotContain("sp.GetRequiredService<IContentStream>()", academia, StringComparison.Ordinal);
    }
}
