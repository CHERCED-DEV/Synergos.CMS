using System.Xml.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services.Catalog;

namespace Synergos.CMS.Tests.Controllers;

/// <summary>
/// El correo de la reserva lleva a la «Mi reserva» que declara la estadía (006-viajes-hoteles, D-006-H3): sin ella, a la
/// página de la propia estadía; sin página, a la ruta configurada. Con los motores de verdad del CMS, como
/// <see cref="MiReservaTests"/>: la reserva se aparta y se cobra.
/// </summary>
public sealed class MiReservaDeLaEstadiaTests : IDisposable
{
    private static readonly DateOnly Entrada = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30);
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

    /// <summary>Las estadías sembradas con sus páginas, como las sirve la fuente del CMS.</summary>
    private sealed class EstadiasConPaginas(IReadOnlyDictionary<string, (string? Url, string? MiReserva)> paginas)
        : IStayContentProvider
    {
        private readonly StubStayContentProvider _sembradas = new();

        public async Task<StayDetail?> GetStayAsync(string stayRef, CancellationToken cancellationToken = default)
            => await _sembradas.GetStayAsync(stayRef, cancellationToken) is { } estadia
                && paginas.TryGetValue(estadia.StayId, out var p)
                    ? estadia with { Url = p.Url, ReservationPageUrl = p.MiReserva }
                    : await _sembradas.GetStayAsync(stayRef, cancellationToken);
    }

    private readonly StubPaymentProvider _pagos = new();
    private readonly Buzon _buzon = new();
    private readonly HmacLlaveDeLaReserva _llaves = new("llave-de-prueba-de-mi-reserva"u8.ToArray());

    public void Dispose() => _pagos.Dispose();

    private BookingController Asistente(IStayContentProvider estadias, ReservaSettings ajustes)
    {
        var politica = new StubCancellationPolicyEvaluator();
        var precios = Substitute.For<IPriceFormatter>();
        precios.Format(Arg.Any<decimal>(), Arg.Any<string?>()).Returns(ci => $"$ {ci.ArgAt<decimal>(0)}");
        var motor = new ReservaDeHotelQueAvisa(
            new StubHotelBookingService(
                new StubReservationService(), _pagos, politica, Substitute.For<IAuditTrailWriter>(), () => DateTimeOffset.UtcNow, Bogota),
            _buzon, _llaves, ajustes, politica, estadias, () => DateTimeOffset.UtcNow, Bogota);
        return new BookingController(
            new StubRoomAvailabilityProvider(), motor, politica, precios, NullLogger<BookingController>.Instance,
            TimeProvider.System, Microsoft.Extensions.Options.Options.Create(new ListadosSettings()), estadias, _llaves);
    }

    private static readonly Dictionary<string, (string? Url, string? MiReserva)> Paginas = new()
    {
        ["ctg-getsemani"] = ("/viajes/casa-getsemani-boutique/", null),
        ["ctg-bocagrande"] = ("/viajes/torre-bocagrande-beach-resort/", "/hoteles/mi-reserva/"),
    };

    /// <summary>Aparta, cobra y cancela como el asistente; devuelve el id y los dos correos.</summary>
    private async Task<(string Id, NotificationEvent Confirmada, NotificationEvent Cancelada)> ReservarYCancelarAsync(
        BookingController asistente, string tipo)
    {
        var apartada = (BookingController.ReservationResponse)Assert.IsType<OkObjectResult>(await asistente.Hold(
            new BookingController.HoldRequest(
                Entrada, Entrada.AddDays(2), [new BookingController.RoomOccupancyRequest(2, null)],
                RoomTypeCode: tipo, RatePlanCode: $"{tipo}-FLEX", GuestName: "Ana Pérez", GuestEmail: "ana@ejemplo.test",
                TotalPrice: 440_000m, Currency: "COP"), default)).Value!;
        Assert.IsType<OkObjectResult>(await asistente.Pay(new BookingController.PayRequest(apartada.ReservationId), default));
        var confirmada = _buzon.Avisos.Single(a => a.SubjectId == apartada.ReservationId);
        var consulta = confirmada.ActionPath![(confirmada.ActionPath!.IndexOf('?', StringComparison.Ordinal) + 1)..];
        var llave = Uri.UnescapeDataString(consulta.Split('&').Single(p => p.StartsWith("reserva=", StringComparison.Ordinal))["reserva=".Length..]);
        Assert.IsType<OkObjectResult>(
            await asistente.Cancel(new BookingController.CancelRequest(null, null, llave), default));
        var cancelada = _buzon.Avisos.Single(a => a.Type == NotificationTypes.HotelReservationCancelled
            && a.SubjectId == apartada.ReservationId);
        Assert.Equal(apartada.ReservationId, _llaves.Abrir(llave));
        return (apartada.ReservationId, confirmada, cancelada);
    }

    [Fact]
    public async Task Getsemani_lleva_a_su_pagina_y_Torre_Bocagrande_a_la_Mi_reserva_que_declara()
    {
        var asistente = Asistente(new EstadiasConPaginas(Paginas), new ReservaSettings());

        var (_, gts, gtsCancelada) = await ReservarYCancelarAsync(asistente, "GTS");
        var (_, std, stdCancelada) = await ReservarYCancelarAsync(asistente, "STD");

        Assert.Equal("Casa Getsemaní Boutique", gts.Data!["Estadía"]);
        Assert.StartsWith("/viajes/casa-getsemani-boutique/?reserva=", gts.ActionPath);
        Assert.Equal(gts.ActionPath, gtsCancelada.ActionPath);
        Assert.Equal("Torre Bocagrande Beach Resort", std.Data!["Estadía"]);
        Assert.StartsWith("/hoteles/mi-reserva/?reserva=", std.ActionPath);
        Assert.Equal(std.ActionPath, stdCancelada.ActionPath);
    }

    [Fact]
    public async Task Una_estadia_sin_pagina_cae_a_la_ruta_configurada()
    {
        var asistente = Asistente(new StubStayContentProvider(), new ReservaSettings { Ruta = "/reservas/ver/?codigo=1&reserva={llave}" });

        var (_, confirmada, cancelada) = await ReservarYCancelarAsync(asistente, "GTS");

        Assert.Equal("Casa Getsemaní Boutique", confirmada.Data!["Estadía"]);
        Assert.StartsWith("/reservas/ver/?codigo=1&reserva=", confirmada.ActionPath);
        Assert.StartsWith("/reservas/ver/?codigo=1&reserva=", cancelada.ActionPath);
    }

    [Theory] // una página que no es una ruta del sitio no es adónde lleva el correo: se pasa a la siguiente
    [InlineData("https://otro.example/mi-reserva/")]
    [InlineData("//otro.example/mi-reserva/")]
    [InlineData("/\\otro.example/mi-reserva/")]
    [InlineData("#")]
    [InlineData("mi-reserva/")]
    public void La_pagina_que_no_es_del_sitio_no_se_usa(string pagina)
    {
        var ajustes = new ReservaSettings();

        Assert.Null(ajustes.EnlaceEn(pagina, "RSV-1"));
        Assert.Null(ajustes.EnlaceEn(null, "RSV-1"));
        Assert.Equal("/viajes/x/?reserva=RSV-x%2By", ajustes.EnlaceEn("/viajes/x/", "RSV-x+y"));
        Assert.Equal("/viajes/x/?a=1&reserva=RSV-1", ajustes.EnlaceEn("/viajes/x/?a=1", "RSV-1"));
    }

    [Fact] // «Página de "Mi reserva"»: lo que el esquema ofrece al editor es lo que la fuente del CMS lee
    public void El_esquema_ofrece_la_pagina_de_Mi_reserva_que_la_fuente_lee()
    {
        var propiedad = XDocument.Load(Path.Combine(RaizDelRepo(), "Synergos.CMS.Web", "uSync", "v9", "ContentTypes", "staylisting.config"))
            .Descendants("GenericProperty")
            .Single(p => (string?)p.Element("Alias") == UmbracoStayContentSource.ReservationPageAlias);

        Assert.Equal("Umbraco.ContentPicker", (string?)propiedad.Element("Type"));
        Assert.Equal("false", (string?)propiedad.Element("Mandatory"));
        Assert.Equal("Nothing", (string?)propiedad.Element("Variations"));
        Assert.InRange(((string)propiedad.Element("Description")!).Length, 1, 120);
    }

    private static string RaizDelRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
