using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services.Lecturas;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// El «desde» de las estadías (006, vuelta 4, D-006-P4): lo más barato por noche que cotiza el MISMO motor que cobra, para
/// 1 habitación y 2 adultos, en la noche de mañana en Bogotá; en la tarjeta del listado y en la ficha, y nada cuando el
/// motor falla, tarda o no tiene cupo.
/// </summary>
public sealed class PrecioDesdeDeLasEstadiasTests
{
    private static readonly TimeZoneInfo Bogota = PrecioDesdeDeLasEstadias.ZonaDeBogota();

    /// <summary>Las 10:00 del 4 de diciembre en Bogotá.</summary>
    private static readonly DateTimeOffset Manana = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);

    private static readonly ConsultaDelCatalogo Todo = new(null, new Dictionary<string, IReadOnlyList<string>>(), null, 1, 48);

    private static readonly string[] ConHabitaciones = ["ctg-getsemani", "ctg-bocagrande", "med-provenza", "bog-zonat"];

    private static readonly IPriceFormatter Precios = new EsCoPriceFormatter(new CartSettings());

    private static ILecturaDelCatalogo Lectura(PrecioDesdeDeLasEstadias desde)
        => CatalogoDeEstadias.Lectura(new StubStayContentProvider(), new CatalogSettings(), desde);

    private static async Task<Dictionary<string, ElementoDelCatalogo>> TarjetasAsync(ILecturaDelCatalogo lectura)
        => (await lectura.ListarAsync(Todo)).Elementos.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public async Task El_precio_de_la_tarjeta_es_el_que_cotiza_el_asistente_para_esa_noche_con_el_motor_de_verdad()
    {
        var reloj = new RelojManual(Manana);
        var motor = new StubRoomAvailabilityProvider();
        var estadias = new StubStayContentProvider();
        var desde = new PrecioDesdeDeLasEstadias(motor, Precios, reloj, Bogota);
        var tarjetas = await TarjetasAsync(CatalogoDeEstadias.Lectura(estadias, new CatalogSettings(), desde));
        var asistente = new BookingController(
            motor, Substitute.For<IHotelBookingService>(), new StubCancellationPolicyEvaluator(), Precios,
            NullLogger<BookingController>.Instance, reloj,
            Microsoft.Extensions.Options.Options.Create(new ListadosSettings()), estadias);
        var noche = desde.Noche();

        foreach (var id in ConHabitaciones)
        {
            var cotizado = (BookingController.SearchResponse)Assert.IsType<OkObjectResult>(await asistente.Search(
                new BookingController.SearchRequest(noche, noche.AddDays(1), [new BookingController.RoomOccupancyRequest(2, null)], id),
                CancellationToken.None)).Value!;
            var masBarata = cotizado.Offers.MinBy(o => o.TotalPrice)!;

            var precio = tarjetas[id].Precio;
            Assert.NotNull(precio);
            Assert.Equal(masBarata.TotalPrice, precio.Monto);
            Assert.Equal(masBarata.TotalPriceFormatted, precio.Texto);
            Assert.Equal($"Desde {masBarata.TotalPriceFormatted} por noche", precio.Rotulo);
        }

        Assert.Equal("Desde $ 198.000 por noche", tarjetas["ctg-getsemani"].Precio!.Rotulo);
        Assert.Equal("Desde $ 198.000 por noche", tarjetas["ctg-bocagrande"].Precio!.Rotulo);
        Assert.Equal("Desde $ 288.000 por noche", tarjetas["med-provenza"].Precio!.Rotulo);
        Assert.Equal("Desde $ 432.000 por noche", tarjetas["bog-zonat"].Precio!.Rotulo);
    }

    [Fact]
    public async Task Las_estadias_sin_habitaciones_van_sin_precio_y_el_listado_sale_entero()
    {
        var tarjetas = await TarjetasAsync(Lectura(new PrecioDesdeDeLasEstadias(
            new StubRoomAvailabilityProvider(), Precios, new RelojManual(Manana), Bogota)));

        Assert.Equal(6, tarjetas.Count);
        Assert.Null(tarjetas["eje-salento"].Precio);
        Assert.Null(tarjetas["eje-filandia"].Precio);
    }

    [Fact]
    public async Task Si_el_motor_falla_no_hay_precio_y_el_listado_sale_igual()
    {
        var motor = Substitute.For<IRoomAvailabilityProvider>();
        motor.SearchAsync(Arg.Any<AvailabilityQuery>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("el motor no responde"));

        var tarjetas = await TarjetasAsync(Lectura(new PrecioDesdeDeLasEstadias(motor, Precios, new RelojManual(Manana), Bogota)));

        Assert.Equal(6, tarjetas.Count);
        Assert.All(tarjetas.Values, t => Assert.Null(t.Precio));
    }

    [Fact]
    public async Task Si_el_motor_tarda_mas_que_el_plazo_no_hay_precio()
    {
        var reloj = new RelojManual(Manana);
        var motor = Substitute.For<IRoomAvailabilityProvider>();
        var preguntado = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        motor.SearchAsync(Arg.Any<AvailabilityQuery>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            preguntado.TrySetResult();
            return new TaskCompletionSource<IReadOnlyList<RoomOffer>>().Task;
        });
        var desde = new PrecioDesdeDeLasEstadias(motor, Precios, reloj, Bogota, plazo: TimeSpan.FromSeconds(2));

        var listando = TarjetasAsync(Lectura(desde));
        await preguntado.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(listando.IsCompleted);

        reloj.Avanzar(TimeSpan.FromSeconds(2));
        var tarjetas = await listando.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(6, tarjetas.Count);
        Assert.All(tarjetas.Values, t => Assert.Null(t.Precio));
    }

    [Fact]
    public async Task Sin_cupo_esa_noche_no_hay_precio()
    {
        var motor = Substitute.For<IRoomAvailabilityProvider>();
        motor.SearchAsync(Arg.Any<AvailabilityQuery>(), Arg.Any<CancellationToken>()).Returns(
            [Oferta("GTS", 198_000m, cupo: 0), Oferta("STD", 220_000m)]);

        var tarjetas = await TarjetasAsync(Lectura(new PrecioDesdeDeLasEstadias(motor, Precios, new RelojManual(Manana), Bogota)));

        Assert.Null(tarjetas["ctg-getsemani"].Precio);
        Assert.Equal(220_000m, tarjetas["ctg-bocagrande"].Precio!.Monto);
    }

    [Fact]
    public async Task Con_ofertas_en_dos_monedas_no_hay_precio()
    {
        var motor = Substitute.For<IRoomAvailabilityProvider>();
        motor.SearchAsync(Arg.Any<AvailabilityQuery>(), Arg.Any<CancellationToken>()).Returns(
            [Oferta("STD", 220_000m), Oferta("DLX", 80m, moneda: "USD")]);

        var tarjetas = await TarjetasAsync(Lectura(new PrecioDesdeDeLasEstadias(motor, Precios, new RelojManual(Manana), Bogota)));

        Assert.Null(tarjetas["ctg-bocagrande"].Precio);
    }

    [Fact]
    public async Task Pregunta_al_motor_por_una_noche_una_habitacion_y_dos_adultos_desde_manana_en_Bogota()
    {
        // Las 23:30 del 4 de diciembre en Bogotá ya son las 04:30 del 5 en UTC: la noche es la del 5, no la del 6.
        var reloj = new RelojManual(new DateTimeOffset(2026, 12, 5, 4, 30, 0, TimeSpan.Zero));
        var motor = Substitute.For<IRoomAvailabilityProvider>();
        motor.SearchAsync(Arg.Any<AvailabilityQuery>(), Arg.Any<CancellationToken>()).Returns([Oferta("GTS", 198_000m)]);
        var desde = new PrecioDesdeDeLasEstadias(motor, Precios, reloj, Bogota);

        await TarjetasAsync(Lectura(desde));

        Assert.Equal(new DateOnly(2026, 12, 5), desde.Noche());
        await motor.Received(1).SearchAsync(
            Arg.Is<AvailabilityQuery>(q => q.CheckIn == new DateOnly(2026, 12, 5)
                && q.CheckOut == new DateOnly(2026, 12, 6)
                && q.Rooms.Count == 1
                && q.Rooms[0].Adults == 2
                && q.Rooms[0].ChildAges.Count == 0),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Lo_cotizado_vale_diez_minutos_y_a_medianoche_cambia_la_llave()
    {
        // 23:50 en Bogotá.
        var reloj = new RelojManual(new DateTimeOffset(2026, 12, 5, 4, 50, 0, TimeSpan.Zero));
        var motor = Substitute.For<IRoomAvailabilityProvider>();
        motor.SearchAsync(Arg.Any<AvailabilityQuery>(), Arg.Any<CancellationToken>()).Returns([Oferta("GTS", 198_000m)]);
        var lectura = Lectura(new PrecioDesdeDeLasEstadias(motor, Precios, reloj, Bogota));

        await TarjetasAsync(lectura);
        reloj.Avanzar(TimeSpan.FromMinutes(5));
        await TarjetasAsync(lectura);
        Assert.Single(motor.ReceivedCalls());

        // 00:05 del 5: la misma estadía, otra noche, otra llave (aunque no hayan pasado los diez minutos).
        reloj.Avanzar(TimeSpan.FromMinutes(10));
        await TarjetasAsync(lectura);
        Assert.Equal(2, motor.ReceivedCalls().Count());

        reloj.Avanzar(TimeSpan.FromMinutes(9));
        await TarjetasAsync(lectura);
        Assert.Equal(2, motor.ReceivedCalls().Count());

        reloj.Avanzar(TimeSpan.FromMinutes(1));
        await TarjetasAsync(lectura);
        Assert.Equal(3, motor.ReceivedCalls().Count());
    }

    [Fact]
    public async Task Lo_que_fallo_no_se_guarda()
    {
        var motor = Substitute.For<IRoomAvailabilityProvider>();
        motor.SearchAsync(Arg.Any<AvailabilityQuery>(), Arg.Any<CancellationToken>()).Returns(
            _ => throw new HttpRequestException("caído"),
            _ => Task.FromResult<IReadOnlyList<RoomOffer>>([Oferta("GTS", 198_000m)]));
        var lectura = Lectura(new PrecioDesdeDeLasEstadias(motor, Precios, new RelojManual(Manana), Bogota));

        Assert.Null((await TarjetasAsync(lectura))["ctg-getsemani"].Precio);
        Assert.Equal(198_000m, (await TarjetasAsync(lectura))["ctg-getsemani"].Precio!.Monto);
    }

    [Fact]
    public async Task La_ficha_y_los_elementos_llevan_el_mismo_desde_que_la_tarjeta()
    {
        var lectura = Lectura(new PrecioDesdeDeLasEstadias(
            new StubRoomAvailabilityProvider(), Precios, new RelojManual(Manana), Bogota));

        var ficha = await lectura.FichaAsync("ctg-getsemani");
        var elementos = await lectura.ElementosAsync(["ctg-bocagrande", "eje-salento"]);
        var enLaPagina = await FichaDeLaEstadiaEnLaPagina.DesdeAsync([lectura], "ctg-getsemani");

        Assert.Equal("Desde $ 198.000 por noche", ficha!.Elemento.Precio!.Rotulo);
        Assert.Equal("Desde $ 198.000 por noche", elementos[0].Precio!.Rotulo);
        Assert.Null(elementos[1].Precio);
        Assert.Equal("Desde $ 198.000 por noche", enLaPagina);
        Assert.Null(await FichaDeLaEstadiaEnLaPagina.DesdeAsync([lectura], "eje-salento"));
        Assert.Null(await FichaDeLaEstadiaEnLaPagina.DesdeAsync([], "ctg-getsemani"));
    }

    [Fact]
    public async Task La_lectura_sin_desde_sale_como_antes()
    {
        var tarjetas = await TarjetasAsync(CatalogoDeEstadias.Lectura(new StubStayContentProvider(), new CatalogSettings()));

        Assert.All(tarjetas.Values, t => Assert.Null(t.Precio));
    }

    [Fact]
    public async Task La_lectura_ordena_como_el_editor_ordena_el_arbol_con_el_nombre_de_desempate()
    {
        // El orden de la portada de la tanda 99, que es el del árbol (D-006-P4b), y no el alfabético.
        var sembradas = (await new StubStayContentProvider().GetAllAsync()).ToDictionary(s => s.StayId);
        var enElArbol = new[] { "ctg-getsemani", "ctg-bocagrande", "med-provenza", "bog-zonat", "eje-salento", "eje-filandia" };
        var fuente = new FuenteFija(
        [
            .. Enumerable.Reverse(enElArbol).Select(id => sembradas[id] with { TreeOrder = Array.IndexOf(enElArbol, id) }),
            sembradas["ctg-getsemani"] with { StayId = "sin-lugar-b", Name = "B sin lugar", TreeOrder = null },
            sembradas["ctg-getsemani"] with { StayId = "sin-lugar-a", Name = "A sin lugar", TreeOrder = null },
            sembradas["ctg-getsemani"] with { StayId = "empate-z", Name = "Z empate", TreeOrder = 9 },
            sembradas["ctg-getsemani"] with { StayId = "empate-m", Name = "M empate", TreeOrder = 9 },
        ]);

        var listado = await CatalogoDeEstadias.Lectura(fuente, new CatalogSettings()).ListarAsync(Todo);

        Assert.Equal(
            [.. enElArbol, "empate-m", "empate-z", "sin-lugar-a", "sin-lugar-b"],
            listado.Elementos.Select(e => e.Id));
    }

    private sealed class FuenteFija(IReadOnlyList<StayDetail> estadias) : ICatalogSource<StayDetail>
    {
        public Task<IReadOnlyList<StayDetail>> GetAllAsync(string? scope = null, CancellationToken cancellationToken = default)
            => Task.FromResult(estadias);
    }

    [Fact]
    public void El_listado_pinta_el_rotulo_de_la_lectura_y_si_no_lo_trae_el_precio_y_si_no_hay_precio_nada()
    {
        var tarjetas = ListadoDelCatalogoEnLaPagina.Tarjetas(
            new ListadoDelCatalogo(
                [
                    Elemento("con-rotulo", new Precio(198_000m, "COP", "$ 198.000", "Desde $ 198.000 por noche")),
                    Elemento("sin-rotulo", new Precio(45_000m, "COP", "$ 45.000")),
                    Elemento("sin-precio", null),
                ],
                [], 3, 1, 12),
            null);

        Assert.Equal("Desde $ 198.000 por noche", tarjetas[0].Precio);
        Assert.Equal("$ 45.000", tarjetas[1].Precio);
        Assert.Null(tarjetas[2].Precio);
    }

    [Fact]
    public void Sin_rotulo_el_precio_no_cambia_en_el_json()
    {
        var json = JsonSerializer.Serialize(new Precio(45_000m, "COP", "$ 45.000"));
        var conRotulo = JsonSerializer.Serialize(new Precio(198_000m, "COP", "$ 198.000", "Desde $ 198.000 por noche"));

        Assert.DoesNotContain("Rotulo", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Desde $ 198.000 por noche", JsonDocument.Parse(conRotulo).RootElement.GetProperty("Rotulo").GetString());
    }

    [Theory]
    [InlineData("Desde {0} por noche", "Desde $ 198.000 por noche")]
    [InlineData("From {0} per night", "From $ 198.000 per night")]
    [InlineData(null, "Desde $ 198.000 por noche")]
    [InlineData("", "Desde $ 198.000 por noche")]
    [InlineData(RotuloDelPrecioDesde.Clave, "Desde $ 198.000 por noche")]
    [InlineData("Desde por noche", "Desde $ 198.000 por noche")]
    [InlineData("Desde {0} por {1} noches", "Desde $ 198.000 por noche")]
    public void El_rotulo_sale_del_diccionario_y_uno_roto_cae_al_de_siempre(string? plantilla, string esperado)
        => Assert.Equal(esperado, RotuloDelPrecioDesde.Rotulo(plantilla, "$ 198.000"));

    [Fact]
    public void La_clave_del_rotulo_esta_en_el_diccionario_con_su_precio()
    {
        var archivo = Path.Combine(RaizDelRepo(), "Synergos.CMS.Web", "uSync", "v9", "Dictionary", "stay.pricefrom.config");
        var diccionario = System.Xml.Linq.XDocument.Load(archivo).Root!;

        Assert.Equal(RotuloDelPrecioDesde.Clave, diccionario.Attribute("Alias")!.Value);
        Assert.All(diccionario.Descendants("Translation"), t => Assert.Contains("{0}", t.Value, StringComparison.Ordinal));
        Assert.Equal(
            "Desde {0} por noche",
            diccionario.Descendants("Translation").Single(t => t.Attribute("Language")!.Value == "es-CO").Value);
    }

    private static string RaizDelRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("No se encontró la raíz del repo.");
    }

    private static ElementoDelCatalogo Elemento(string id, Precio? precio)
        => new(id, id, null, precio, null, null, null, new Dictionary<string, string>());

    private static RoomOffer Oferta(string codigo, decimal total, int cupo = 3, string moneda = "COP")
        => new(codigo, codigo, $"{codigo}-NREF", "RO", total, moneda, false, 1, cupo);

    /// <summary>
    /// Un reloj que sólo avanza cuando la prueba lo dice: el plazo vence en el instante en que se avanza, no cuando el pool
    /// tenga un hilo libre (el de <c>TimeoutMiddlewareTests</c>).
    /// </summary>
    private sealed class RelojManual(DateTimeOffset inicio) : TimeProvider
    {
        private readonly List<Temporizador> _temporizadores = [];
        private DateTimeOffset _ahora = inicio;

        public override DateTimeOffset GetUtcNow() => _ahora;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var temporizador = new Temporizador(this, callback, state);
            temporizador.Change(dueTime, period);
            lock (_temporizadores) _temporizadores.Add(temporizador);
            return temporizador;
        }

        /// <summary>Pasa <paramref name="cuanto"/> y dispara, en este hilo, lo que venció.</summary>
        public void Avanzar(TimeSpan cuanto)
        {
            _ahora += cuanto;
            List<Temporizador> vencidos;
            lock (_temporizadores) vencidos = _temporizadores.Where(t => t.Vence is { } v && v <= _ahora).ToList();
            foreach (var t in vencidos) t.Disparar();
        }

        private sealed class Temporizador(RelojManual reloj, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset? Vence { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Vence = dueTime == Timeout.InfiniteTimeSpan ? null : reloj._ahora + dueTime;
                return true;
            }

            public void Disparar()
            {
                Vence = null;
                callback(state);
            }

            public void Dispose() => Vence = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
