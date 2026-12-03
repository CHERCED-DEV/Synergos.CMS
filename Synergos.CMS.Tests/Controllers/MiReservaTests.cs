using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Controllers;

namespace Synergos.CMS.Tests.Controllers;

/// <summary>
/// «Mi reserva» de la directa (006-viajes-hoteles, D-006-H2): el correo de la reserva trae una llave firmada, con ella
/// se ve y se cancela la reserva, y con ninguna otra cosa. Con los motores de verdad del CMS —reservas, pagos y la
/// política—, porque lo que se prueba mueve plata.
/// </summary>
public sealed class MiReservaTests : IDisposable
{
    private static readonly DateOnly Entrada = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30);
    private static readonly DateOnly Salida = Entrada.AddDays(2);
    private static readonly TimeZoneInfo Bogota = new ListadosSettings().Zona()!;

    private sealed class Buzon : ITransactionalNotifier
    {
        public List<NotificationEvent> Avisos { get; } = new();

        public Task DispatchAsync(NotificationEvent notification, CancellationToken cancellationToken = default)
        {
            Avisos.Add(notification);
            return Task.CompletedTask;
        }
    }

    private readonly StubPaymentProvider _pagos = new();
    private readonly Buzon _buzon = new();
    private readonly HmacLlaveDeLaReserva _llaves = new("llave-de-prueba-de-mi-reserva"u8.ToArray());
    private readonly IHotelBookingService _motor;
    private readonly BookingController _sut;

    public MiReservaTests()
    {
        var politica = new StubCancellationPolicyEvaluator();
        var estadias = new StubStayContentProvider();
        var precios = Substitute.For<IPriceFormatter>();
        precios.Format(Arg.Any<decimal>(), Arg.Any<string?>()).Returns(ci => $"$ {ci.ArgAt<decimal>(0)}");
        var motor = _motor = new ReservaDeHotelQueAvisa(
            new StubHotelBookingService(
                new StubReservationService(), _pagos, politica, Substitute.For<IAuditTrailWriter>(), () => DateTimeOffset.UtcNow, Bogota),
            _buzon, _llaves, new ReservaSettings(), politica, estadias, () => DateTimeOffset.UtcNow, Bogota);
        _sut = new BookingController(
            new StubRoomAvailabilityProvider(), motor, politica, precios, NullLogger<BookingController>.Instance,
            TimeProvider.System, Microsoft.Extensions.Options.Options.Create(new ListadosSettings()), estadias, _llaves);
    }

    public void Dispose() => _pagos.Dispose();

    private static T Body<T>(IActionResult resultado) => (T)Assert.IsType<OkObjectResult>(resultado).Value!;

    /// <summary>Aparta y cobra como el asistente; devuelve el id y la llave que llegó en el correo.</summary>
    private async Task<(string Id, string Llave)> ReservarAsync(string tipo, string tarifa, decimal total)
    {
        var apartada = Body<BookingController.ReservationResponse>(await _sut.Hold(new BookingController.HoldRequest(
            Entrada, Salida, [new BookingController.RoomOccupancyRequest(2, null)],
            RoomTypeCode: tipo, RatePlanCode: tarifa, GuestName: "Ana Pérez", GuestEmail: "ana@ejemplo.test",
            TotalPrice: total, Currency: "COP"), default));
        Assert.IsType<OkObjectResult>(await _sut.Pay(new BookingController.PayRequest(apartada.ReservationId), default));

        var aviso = _buzon.Avisos.Last(a => a.SubjectId == apartada.ReservationId);
        var enlace = aviso.ActionPath!;
        var consulta = enlace[(enlace.IndexOf('?', StringComparison.Ordinal) + 1)..];
        var llave = Uri.UnescapeDataString(consulta["reserva=".Length..]);
        return (apartada.ReservationId, llave);
    }

    [Fact]
    public async Task El_correo_de_la_reserva_confirmada_trae_el_enlace_cuya_llave_abre_esa_reserva()
    {
        var (id, llave) = await ReservarAsync("STD", "STD-FLEX", 440_000m);

        var aviso = Assert.Single(_buzon.Avisos);
        Assert.Equal(NotificationTypes.HotelReservationConfirmed, aviso.Type);
        Assert.Equal("ana@ejemplo.test", aviso.ToEmail);
        Assert.StartsWith("/hoteles/mi-reserva/?reserva=", aviso.ActionPath);
        Assert.Equal("Torre Bocagrande Beach Resort", aviso.Data!["Estadía"]);
        Assert.Equal(id, _llaves.Abrir(llave));

        // Cobrar otra vez lo ya confirmado no manda otro correo.
        await _sut.Pay(new BookingController.PayRequest(id), default);
        Assert.Single(_buzon.Avisos);
    }

    [Fact]
    public async Task La_llave_de_una_reserva_no_lee_ni_cancela_la_otra()
    {
        var (a, llaveA) = await ReservarAsync("STD", "STD-FLEX", 440_000m);
        var (b, _) = await ReservarAsync("DLX", "DLX-FLEX", 640_000m);

        Assert.Equal(a, Body<BookingController.MiReservaResponse>(await _sut.MiReserva(llaveA, default)).ReservationId);
        Assert.IsType<NotFoundObjectResult>(await _sut.Get(b, llaveA, default));
        Assert.IsType<NotFoundObjectResult>(await _sut.Cancel(new BookingController.CancelRequest(b, null, llaveA), default));
        Assert.IsType<NotFoundObjectResult>(await _sut.Cancel(new BookingController.CancelRequest(b, null, null), default));

        Assert.IsType<OkObjectResult>(await _sut.Cancel(new BookingController.CancelRequest(null, null, llaveA), default));
        Assert.Equal(nameof(ReservationStatus.Cancelled),
            Body<BookingController.ReservationResponse>(await _sut.Get(a, llaveA, default)).Status);
        Assert.Equal(ReservationStatus.Confirmed, (await _motor.GetAsync(b))!.Status);
    }

    [Fact]
    public async Task Cancelar_a_tiempo_devuelve_lo_que_Mi_reserva_dijo_antes_y_el_correo_lo_cuenta()
    {
        var (id, llave) = await ReservarAsync("GTS", "GTS-FLEX", 440_000m);

        var antes = Body<BookingController.MiReservaResponse>(await _sut.MiReserva(llave, default));
        Assert.True(antes.Cancelacion.Puede);
        Assert.Equal(440_000m, antes.Cancelacion.Devuelto);
        Assert.Equal(0m, antes.Cancelacion.Retenido);

        var cancelada = Body<BookingController.CancelResponse>(
            await _sut.Cancel(new BookingController.CancelRequest(null, null, llave), default));
        Assert.Equal(nameof(ReservationStatus.Cancelled), cancelada.Status);

        // Lo devuelto, leído en el proveedor de pagos: lo mismo que se anunció.
        var reserva = Body<BookingController.ReservationResponse>(await _sut.Get(id, llave, default));
        var pago = await _pagos.GetStatusAsync(reserva.PaymentSessionId!);
        Assert.Equal(antes.Cancelacion.Devuelto, pago.AmountRefunded);

        var aviso = _buzon.Avisos.Single(a => a.Type == NotificationTypes.HotelReservationCancelled);
        Assert.Equal("$ 440.000", aviso.Data!["Te devolvemos"]);
        Assert.Equal("$ 0", aviso.Data["Se retiene"]);

        var despues = Body<BookingController.MiReservaResponse>(await _sut.MiReserva(llave, default));
        Assert.False(despues.Cancelacion.Puede);
        Assert.Equal("La reserva ya está cancelada.", despues.Cancelacion.Motivo);

        // Cancelar lo ya cancelado no manda otro correo ni devuelve dos veces.
        await _sut.Cancel(new BookingController.CancelRequest(null, null, llave), default);
        Assert.Single(_buzon.Avisos, a => a.Type == NotificationTypes.HotelReservationCancelled);
        Assert.Equal(440_000m, (await _pagos.GetStatusAsync(reserva.PaymentSessionId!)).AmountRefunded);
    }

    [Fact]
    public async Task Una_tarifa_no_reembolsable_dice_antes_que_no_se_devuelve_nada_y_no_devuelve_nada()
    {
        var (id, llave) = await ReservarAsync("ZNT", "ZNT-NREF", 864_000m);

        var antes = Body<BookingController.MiReservaResponse>(await _sut.MiReserva(llave, default));
        Assert.False(antes.Cancelacion.Reembolsable);
        Assert.Equal(0m, antes.Cancelacion.Devuelto);
        Assert.Equal(864_000m, antes.Cancelacion.Retenido);

        await _sut.Cancel(new BookingController.CancelRequest(null, null, llave), default);

        var reserva = Body<BookingController.ReservationResponse>(await _sut.Get(id, llave, default));
        Assert.Equal(0m, (await _pagos.GetStatusAsync(reserva.PaymentSessionId!)).AmountRefunded);
        Assert.Equal("$ 0", _buzon.Avisos.Single(a => a.Type == NotificationTypes.HotelReservationCancelled).Data!["Te devolvemos"]);
    }
}
