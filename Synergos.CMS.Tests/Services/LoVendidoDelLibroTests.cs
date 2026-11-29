using System.Text;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// «Quedan» desde el libro (D-VERT-2.2b): la ficha decía el aforo entero en un festival con entradas vendidas, y el freno
/// de la compra en proceso comparaba contra ese número, así que dos compras a la vez por la última entrada pasaban las dos.
/// </summary>
public sealed class LoVendidoDelLibroTests
{
    private const string Festival = "evt-festival-estereo";
    private static readonly DateTimeOffset Ahora = StubEventTicketingServiceTests.EnVenta;
    private static readonly TimeSpan Apartado = TimeSpan.FromMinutes(15);

    private static readonly ITicketSigner Firmante =
        new HmacTicketSigner(Encoding.UTF8.GetBytes("llave-de-tests-de-lo-vendido"));

    [Fact]
    public async Task Cuentan_las_confirmadas_y_las_pendientes_con_el_apartado_vivo()
    {
        var libro = new EventTicketLedger(now: () => Ahora);
        await Guardar(libro, "confirmada", Festival, "GEN", 3, EventOrderStatus.Confirmed, Ahora.AddDays(-30));
        await Guardar(libro, "pendiente-viva", Festival, "GEN", 2, EventOrderStatus.Pending, Ahora.AddMinutes(-5));
        await Guardar(libro, "pendiente-muerta", Festival, "GEN", 4, EventOrderStatus.Pending, Ahora.AddMinutes(-16));
        await Guardar(libro, "descartada", Festival, "GEN", 5, EventOrderStatus.Discarded, Ahora.AddMinutes(-1));
        await Guardar(libro, "de-otro-evento", "evt-cumbre-tech", "GEN", 6, EventOrderStatus.Confirmed, Ahora.AddDays(-1));
        await Guardar(libro, "vip", Festival, "VIP", 1, EventOrderStatus.Confirmed, Ahora.AddDays(-2));

        var vendido = await new LoVendidoDelLibro(libro, Apartado, () => Ahora).DelEventoAsync(Festival);

        Assert.Equal(5, vendido["GEN"]);
        Assert.Equal(1, vendido["vip"]);
        Assert.Equal(2, vendido.Count);
    }

    [Fact]
    public async Task Quedan_lo_que_ofrece_el_catalogo_menos_lo_vendido_sin_bajar_de_cero()
    {
        var evento = (await new StubEventCatalogProvider().GetEventAsync(Festival))!;
        var gen = evento.Tiers.Single(t => t.Code == "GEN");
        var vip = evento.Tiers.Single(t => t.Code == "VIP");

        var quedan = LoVendidoDelLibro.Descontar(evento, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["gen"] = 7,
            ["VIP"] = vip.Remaining + 10,
        });

        Assert.Equal(gen.Remaining - 7, quedan.Tiers.Single(t => t.Code == "GEN").Remaining);
        Assert.Equal(0, quedan.Tiers.Single(t => t.Code == "VIP").Remaining);
        Assert.Equal(gen.Capacity, quedan.Tiers.Single(t => t.Code == "GEN").Capacity);
        Assert.True(quedan.SoldPercent > evento.SoldPercent);
    }

    [Fact]
    public async Task El_freno_de_la_compra_cuenta_lo_vendido_en_el_libro()
    {
        var libro = new EventTicketLedger(now: () => Ahora);
        var vip = (await new StubEventCatalogProvider().GetEventAsync(Festival))!.Tiers.Single(t => t.Code == "VIP");
        await Guardar(libro, "casi-todo", Festival, "VIP", vip.Remaining - 1, EventOrderStatus.Confirmed, Ahora.AddDays(-1));
        var motor = Motor(libro, new StubReservationService());

        var dos = await Assert.ThrowsAsync<ArgumentException>(() => Comprar(motor, 2, "dos"));
        await Comprar(motor, 1, "una");

        Assert.StartsWith("Aforo insuficiente", dos.Message, StringComparison.Ordinal);
        Assert.Contains("quedan 1", dos.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dos_compras_a_la_vez_por_la_ultima_entrada_no_venden_de_mas()
    {
        var libro = new EventTicketLedger(now: () => Ahora);
        var vip = (await new StubEventCatalogProvider().GetEventAsync(Festival))!.Tiers.Single(t => t.Code == "VIP");
        await Guardar(libro, "casi-todo", Festival, "VIP", vip.Remaining - 1, EventOrderStatus.Confirmed, Ahora.AddDays(-1));
        // El apartado tarda: así las compras se cruzan entre contar lo vendido y anotar su orden, que es donde se
        // vendía de más.
        var motor = Motor(libro, new ApartadoQueTarda(new StubReservationService()));

        var compras = Enumerable.Range(0, 8).Select(i => Task.Run(() => Comprar(motor, 1, $"c{i}"))).ToArray();
        var resultados = await Task.WhenAll(compras.Select(async c =>
        {
            try { await c; return true; }
            catch (ArgumentException e) when (e.Message.StartsWith("Aforo insuficiente", StringComparison.Ordinal)) { return false; }
        }));

        var vendidas = (await new LoVendidoDelLibro(libro, Apartado, () => Ahora).DelEventoAsync(Festival))["VIP"];
        Assert.True(vendidas <= vip.Remaining, $"Se vendieron {vendidas} de {vip.Remaining} entradas VIP.");
        Assert.Equal(1, resultados.Count(r => r));
    }

    private static StubEventTicketingService Motor(EventTicketLedger libro, IReservationService reservas)
        => new(
            new StubEventCatalogProvider(),
            reservas,
            new StubPaymentProvider(),
            null,
            null,
            null,
            () => Ahora,
            signer: Firmante,
            ledger: libro,
            vendido: new LoVendidoDelLibro(libro, Apartado, () => Ahora));

    private static Task<EventCheckoutResult> Comprar(StubEventTicketingService motor, int cuantas, string quien)
        => motor.CheckoutAsync(
            Festival,
            new[] { new EventCheckoutItem("VIP", null, cuantas) },
            Enumerable.Range(0, cuantas).Select(i => new EventAttendeeInfo($"Asistente {quien}{i}", $"{quien}{i}@ejemplo.co", "1001")).ToList());

    private static Task Guardar(
        EventTicketLedger libro, string orden, string evento, string localidad, int unidades, EventOrderStatus estado,
        DateTimeOffset creada)
        => libro.SaveAsync(new PersistedEventOrder(
            orden, evento, $"ses-{orden}", 0m, "COP",
            Enumerable.Range(0, unidades)
                .Select(i => new PersistedEventUnit(localidad, localidad, null, 0m, "COP", "Asistente", "a@ejemplo.co", null, $"res-{orden}-{i}"))
                .ToList(),
            creada) { Status = estado });

    /// <summary>Un motor de reservas cuyo apartado tarda un poco, como uno de verdad.</summary>
    private sealed class ApartadoQueTarda(IReservationService real) : IReservationService
    {
        public Task<Reservation> HoldAsync(ReservationRequest request, CancellationToken cancellationToken = default)
            => real.HoldAsync(request, cancellationToken);

        public async Task<Reservation> HoldItemAsync(TravelItemReservationRequest request, CancellationToken cancellationToken = default)
        {
            await Task.Delay(30, cancellationToken);
            return await real.HoldItemAsync(request, cancellationToken);
        }

        public Task<Reservation> ConfirmAsync(string reservationId, string paymentSessionId, CancellationToken cancellationToken = default)
            => real.ConfirmAsync(reservationId, paymentSessionId, cancellationToken);

        public Task<Reservation> CancelAsync(string reservationId, string reason, CancellationToken cancellationToken = default)
            => real.CancelAsync(reservationId, reason, cancellationToken);

        public Task<Reservation?> GetAsync(string reservationId, CancellationToken cancellationToken = default)
            => real.GetAsync(reservationId, cancellationToken);

        public Task<int> ExpireStaleHoldsAsync(CancellationToken cancellationToken = default)
            => real.ExpireStaleHoldsAsync(cancellationToken);
    }
}
