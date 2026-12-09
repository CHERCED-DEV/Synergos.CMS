using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// «Para ti» con un solo orden y sin rachas largas de lecciones (D-016-F1, B1). El «antes», medido en la real el
/// 2026-12-04: páginas de 20 / 20 / 6 / 3, la secuencia <c>A L11 A8 L23 A6</c> y 1 / 1 / 9 artículos en las primeras
/// 6 / 12 / 20 tarjetas.
/// </summary>
public sealed class FeedEquilibradoTests
{
    private const string Leccion = AutoresDeLasLecciones.TipoDeLaLeccion;
    private const int N = 3;
    private static readonly DateTime Siembra = new(2026, 12, 2, 12, 46, 0, DateTimeKind.Utc);
    private static readonly DateTimeOffset Ahora = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task El_feed_de_la_real_sale_parejo_y_sin_mas_de_tres_lecciones_seguidas()
    {
        var (feed, _) = Armar(ComoLaReal());

        var paginas = await RecorrerAsync(feed);
        var secuencia = string.Concat(paginas.SelectMany(p => p).Select(Letra));

        Assert.Equal([20, 20, 9], paginas.Select(p => p.Count));
        Assert.Equal(49, secuencia.Length);
        Assert.Equal(N, RachaMaxima(secuencia));
        Assert.Equal([2, 3, 5], new[] { 6, 12, 20 }.Select(n => secuencia[..n].Count(c => c == 'A')));
    }

    [Theory]
    [InlineData(34, 15)]
    [InlineData(10, 1)]
    [InlineData(3, 40)]
    [InlineData(60, 25)]
    public async Task Nunca_mas_de_N_lecciones_seguidas_mientras_quede_un_articulo(int lecciones, int articulos)
    {
        var (feed, _) = Armar(Mezcla(lecciones, articulos));

        var lista = (await RecorrerAsync(feed)).SelectMany(p => p).ToList();

        var ultimoArticulo = lista.FindLastIndex(i => i.Kind != Leccion);
        Assert.True(RachaMaxima(string.Concat(lista.Take(ultimoArticulo + 1).Select(Letra))) <= N);
    }

    [Fact]
    public async Task El_orden_es_uno_solo_entre_paginas_y_cada_tipo_va_de_la_mas_nueva_a_la_mas_vieja()
    {
        var (feed, _) = Armar(ComoLaReal());

        var lista = (await RecorrerAsync(feed)).SelectMany(p => p).ToList();

        Assert.Equal(FeedEquilibrado.Equilibrar(ComoLaReal(), N).Select(i => i.Id), lista.Select(i => i.Id));
        foreach (var tipo in lista.GroupBy(i => i.Kind == Leccion))
        {
            var fechas = tipo.Select(i => i.CreatedUtc).ToList();
            Assert.Equal(fechas.OrderByDescending(f => f), fechas);
        }
    }

    [Fact]
    public async Task El_recorrido_trae_cada_publicacion_una_sola_vez()
    {
        var (feed, almacen) = Armar(ComoLaReal());

        var ids = (await RecorrerAsync(feed, porPagina: 7)).SelectMany(p => p).Select(i => i.Id).ToList();

        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(almacen.Todas.Select(i => i.Id).OrderBy(i => i), ids.OrderBy(i => i));
    }

    [Fact]
    public async Task Lo_que_llega_entre_dos_paginas_no_corre_el_desplazamiento()
    {
        var almacen = new Almacen(ComoLaReal());
        var reloj = new Reloj(Ahora);
        var feed = new FeedEquilibrado(almacen, reloj);
        var primera = await feed.GetFeedAsync(new FeedQuery(PageSize: 20));

        almacen.Todas.Insert(0, Item("nueva-leccion", Leccion, Ahora.UtcDateTime.AddMinutes(1)));
        almacen.Todas.Insert(0, Item("nuevo-articulo", "article", Ahora.UtcDateTime.AddMinutes(2)));
        var resto = await RecorrerAsync(feed, desde: primera.NextCursor);

        var ids = primera.Items.Concat(resto.SelectMany(p => p)).Select(i => i.Id).ToList();
        Assert.Equal(49, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.DoesNotContain("nuevo-articulo", ids);

        reloj.Ahora = Ahora.AddMinutes(5);
        var deNuevo = await feed.GetFeedAsync(new FeedQuery(PageSize: 20));
        Assert.Equal("nuevo-articulo", deNuevo.Items[0].Id);
    }

    [Fact]
    public async Task Vacio_solo_lecciones_y_solo_articulos()
    {
        Assert.Empty((await RecorrerAsync(Armar([]).Feed)).SelectMany(p => p));

        var soloLecciones = (await RecorrerAsync(Armar(Mezcla(9, 0)).Feed)).SelectMany(p => p).ToList();
        Assert.Equal(9, soloLecciones.Count);
        Assert.All(soloLecciones, i => Assert.Equal(Leccion, i.Kind));

        var soloArticulos = (await RecorrerAsync(Armar(Mezcla(0, 9)).Feed)).SelectMany(p => p).ToList();
        Assert.Equal(Mezcla(0, 9).OrderByDescending(i => i.CreatedUtc).Select(i => i.Id), soloArticulos.Select(i => i.Id));
    }

    [Theory]
    [InlineData(FeedScope.ForYou, Leccion)]
    [InlineData(FeedScope.ForYou, "article")]
    [InlineData(FeedScope.Following, null)]
    public async Task Siguiendo_y_los_filtros_por_tipo_salen_como_estan(FeedScope alcance, string? tipo)
    {
        var (feed, almacen) = Armar(ComoLaReal());
        var consulta = new FeedQuery(Scope: alcance, Kind: tipo, PageSize: 20);

        var pagina = await feed.GetFeedAsync(consulta);

        Assert.Equal((await almacen.GetFeedAsync(consulta)).Items.Select(i => i.Id), pagina.Items.Select(i => i.Id));
    }

    [Theory]
    [InlineData(49, false)]
    [InlineData(48, true)]
    public async Task El_techo_corta_la_lectura_y_lo_avisa(int techo, bool avisa)
    {
        var almacen = new Almacen(ComoLaReal());
        var avisos = 0;
        var feed = new FeedEquilibrado(almacen, new Reloj(Ahora), techo, _ => avisos++);

        var lista = (await RecorrerAsync(feed)).SelectMany(p => p).ToList();

        Assert.Equal(Math.Min(techo, 49), lista.Count);
        Assert.Equal(avisa, avisos > 0);
        Assert.Equal(almacen.Todas.Take(techo).Select(i => i.Id).OrderBy(i => i), lista.Select(i => i.Id).OrderBy(i => i));
    }

    [Theory]
    [InlineData("off:20")]
    [InlineData("eq:")]
    [InlineData("eq:abc:3")]
    [InlineData("eq:-5:3")]
    public async Task Un_cursor_que_no_es_suyo_empieza_de_nuevo(string cursor)
    {
        var (feed, _) = Armar(ComoLaReal());

        var pagina = await feed.GetFeedAsync(new FeedQuery(Cursor: cursor, PageSize: 20));

        Assert.Equal((await feed.GetFeedAsync(new FeedQuery(PageSize: 20))).Items.Select(i => i.Id), pagina.Items.Select(i => i.Id));
    }

    private static (FeedEquilibrado Feed, Almacen Almacen) Armar(IEnumerable<ContentStreamItem> publicaciones)
    {
        var almacen = new Almacen(publicaciones);
        return (new FeedEquilibrado(almacen, new Reloj(Ahora)), almacen);
    }

    private static async Task<List<List<ContentStreamItem>>> RecorrerAsync(IContentStream feed, int porPagina = 20, string? desde = null)
    {
        var paginas = new List<List<ContentStreamItem>>();
        var cursor = desde;
        do
        {
            var pagina = await feed.GetFeedAsync(new FeedQuery(Cursor: cursor, PageSize: porPagina));
            if (pagina.Items.Count > 0)
            {
                paginas.Add([.. pagina.Items]);
            }

            cursor = pagina.NextCursor;
            Assert.True(paginas.Count < 100, "el cursor no termina");
        }
        while (cursor is not null);

        return paginas;
    }

    /// <summary>
    /// Las 49 de la real, en el orden en que el almacén las entrega: 9 artículos de comunidad sembrados al final, las 34
    /// lecciones con la fecha de la siembra del catálogo y los 6 artículos del equipo, de junio.
    /// </summary>
    private static List<ContentStreamItem> ComoLaReal()
    {
        var comunidad = new[] { 2, 1, 0, -1, -2, -3, -5, -6, -7 }
            .Select((d, i) => Item($"a-comunidad-{i}", "article", new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(d)));
        var lecciones = Enumerable.Range(0, 34).Select(i => Item($"l-{i}", Leccion, Siembra.AddSeconds(-i)));
        var equipo = new[] { 22, 20, 18, 15, 12, 10 }
            .Select((d, i) => Item($"a-equipo-{i}", "article", new DateTime(2026, 6, d, 12, 0, 0, DateTimeKind.Utc)));
        return [.. comunidad, .. lecciones, .. equipo];
    }

    private static List<ContentStreamItem> Mezcla(int lecciones, int articulos)
        => [
            .. Enumerable.Range(0, lecciones).Select(i => Item($"l-{i}", Leccion, Siembra.AddMinutes(-i))),
            .. Enumerable.Range(0, articulos).Select(i => Item($"a-{i}", "article", Siembra.AddMinutes(-7 * i - 3))),
        ];

    private static ContentStreamItem Item(string id, string tipo, DateTime fecha)
        => new(id, tipo, new ContentAuthor("autor", "autor", "Autor", null, false), id, null, fecha, new ContentMetrics(0, 0, 0));

    private static char Letra(ContentStreamItem item) => item.Kind == Leccion ? 'L' : 'A';

    private static int RachaMaxima(string secuencia)
    {
        int racha = 0, maxima = 0;
        foreach (var c in secuencia)
        {
            racha = c == 'L' ? racha + 1 : 0;
            maxima = Math.Max(maxima, racha);
        }

        return maxima;
    }

    /// <summary>Un almacén que pagina por desplazamiento en el orden en que tiene las publicaciones, como el stub.</summary>
    [Fact]
    public async Task Cada_pagina_lee_el_almacen_de_una_vez_si_cabe_bajo_el_techo()
    {
        // Cada lectura de abajo cuesta lo mismo, traiga 20 o 169: el almacén carga todo y el catálogo de cursos se
        // consulta una vez por lectura. Leer de a 100 eran dos lecturas en la piloto, y el doble de latencia.
        var almacen = new Almacen(Mezcla(150, 19));
        var feed = new FeedEquilibrado(almacen, new Reloj(Ahora));

        var pagina = await feed.GetFeedAsync(new FeedQuery(PageSize: 20));

        Assert.Equal(20, pagina.Items.Count);
        Assert.Equal(1, almacen.Lecturas);
    }

    [Fact]
    public async Task Si_abajo_entregan_menos_de_lo_pedido_sigue_leyendo_hasta_el_final()
    {
        var almacen = new Almacen(ComoLaReal(), maximoPorLectura: 10);
        var feed = new FeedEquilibrado(almacen, new Reloj(Ahora));

        var ids = new List<string>();
        string? cursor = null;
        do
        {
            var pagina = await feed.GetFeedAsync(new FeedQuery(Cursor: cursor, PageSize: 20));
            ids.AddRange(pagina.Items.Select(i => i.Id));
            cursor = pagina.NextCursor;
        }
        while (cursor is not null);

        Assert.Equal(almacen.Todas.Select(i => i.Id).Order(), ids.Order());
    }

    private sealed class Almacen(IEnumerable<ContentStreamItem> publicaciones, int maximoPorLectura = int.MaxValue) : IContentStream
    {
        public List<ContentStreamItem> Todas { get; } = [.. publicaciones];

        public int Lecturas { get; private set; }

        public Task<ContentStreamPage> GetFeedAsync(FeedQuery query, CancellationToken cancellationToken = default)
        {
            Lecturas++;
            var filtradas = Todas
                .Where(i => string.IsNullOrWhiteSpace(query.Kind) || i.Kind == query.Kind)
                .Where(i => query.Scope == FeedScope.ForYou || i.Kind == "article")
                .ToList();
            var desde = int.TryParse(query.Cursor, out var d) ? d : 0;
            var pagina = filtradas.Skip(desde).Take(Math.Min(query.PageSize, maximoPorLectura)).ToList();
            var siguiente = desde + pagina.Count;
            return Task.FromResult(new ContentStreamPage(pagina, siguiente < filtradas.Count ? siguiente.ToString(System.Globalization.CultureInfo.InvariantCulture) : null));
        }

        public Task<ContentStreamItem?> GetItemAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(Todas.FirstOrDefault(i => i.Id == id));

        public Task<ContentStreamItem> CreateAsync(NewContentItem item, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class Reloj(DateTimeOffset ahora) : TimeProvider
    {
        public DateTimeOffset Ahora { get; set; } = ahora;

        public override DateTimeOffset GetUtcNow() => Ahora;
    }
}
