using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services;
using Synergos.CMS.Web.Services.Lecturas;
using static Synergos.CMS.Tests.Controllers.Lecturas.LecturasDePrueba;

namespace Synergos.CMS.Tests.Controllers.Lecturas;

/// <summary>
/// «Mis viajes» en las lecturas genéricas de pedidos (D-VERT-3.1b), con DOS personas y el carrito de viaje de verdad: cada
/// una ve sus viajes y sólo los suyos, y el de A, pedido por B, es ajeno. No salen el nombre ni el correo del checkout.
/// </summary>
public sealed class LecturaDePedidosDeViajesContractTests
{
    private const string CorreoDeA = "ana@ejemplo.co";
    private const string CorreoDeB = "beto@ejemplo.co";
    private static readonly DateTimeOffset Salida = new(2027, 1, 15, 0, 0, 0, TimeSpan.FromHours(-5));

    private readonly TravelCartService _carrito = new(
        new StubReservationService(),
        new StubPaymentProvider(),
        new StubOrderTrackingService(TravelCartService.TravelPipeline, null),
        null);

    private async Task<(string DeA, string DeB)> ViajesAsync()
    {
        var deA = await _carrito.CheckoutAsync(
            [
                new TravelCartItem(TravelProductType.Flight, "SYN2200-ECO", "Bogotá → Cartagena · SYN2200", 340_000m, "COP", Salida.AddHours(7), Salida.AddHours(9)),
                new TravelCartItem(TravelProductType.Hotel, "STD/STD-FLEX", "Habitación Estándar (2 noches)", 660_000m, "COP", Salida, Salida.AddDays(2)),
            ],
            new TravelGuest("Ana Viajera", CorreoDeA));
        await _carrito.ConfirmAsync(deA.OrderRef);

        var deB = await _carrito.CheckoutAsync(
            [new TravelCartItem(TravelProductType.Car, "CAR-ECO", "Auto económico (3 días)", 210_000m, "COP", Salida, Salida.AddDays(3))],
            new TravelGuest("Beto Viajero", CorreoDeB));
        return (deA.OrderRef, deB.OrderRef);
    }

    private LecturaDePedidosController Controlador(IMemberAccessGate sesion)
    {
        var lectura = new LecturaDePedidosDeViajes(new ViajesDelViajero(_carrito), Precios());
        return new LecturaDePedidosController(new ILecturaDePedidos[] { lectura }, sesion)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    [Fact]
    public async Task Cada_persona_ve_solo_sus_viajes()
    {
        var (viajeDeA, viajeDeB) = await ViajesAsync();

        var deA = Wire(await Controlador(SesionDe(MiClave, CorreoDeA)).DelMiembro("viajes", default)).GetProperty("pedidos");
        var deB = Wire(await Controlador(SesionDe(OtraClave, CorreoDeB)).DelMiembro("viajes", default)).GetProperty("pedidos");

        Assert.Equal(new[] { viajeDeA }, deA.EnumerateArray().Select(p => p.GetProperty("referencia").GetString()));
        Assert.Equal(new[] { viajeDeB }, deB.EnumerateArray().Select(p => p.GetProperty("referencia").GetString()));

        var viaje = deA[0];
        Assert.Equal("confirmado", viaje.GetProperty("estado").GetString());
        Assert.Equal(1_000_000m, viaje.GetProperty("total").GetProperty("monto").GetDecimal());
        Assert.Equal(
            new[] { "Bogotá → Cartagena · SYN2200", "Habitación Estándar (2 noches)" },
            viaje.GetProperty("lineas").EnumerateArray().Select(l => l.GetProperty("titulo").GetString()));
        Assert.All(viaje.GetProperty("lineas").EnumerateArray(), l => Assert.False(l.GetProperty("puedeDevolverse").GetBoolean()));
        Assert.DoesNotContain(CorreoDeA, viaje.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ana Viajera", viaje.GetRawText(), StringComparison.Ordinal);

        Assert.Equal("pendiente_de_pago", deB[0].GetProperty("estado").GetString());
    }

    /// <summary>La regla de la app: el correo de la sesión sin distinguir mayúsculas.</summary>
    [Fact]
    public async Task El_correo_de_la_sesion_no_distingue_mayusculas()
    {
        var (viajeDeA, _) = await ViajesAsync();

        var deA = Wire(await Controlador(SesionDe(MiClave, "ANA@Ejemplo.co")).DelMiembro("viajes", default)).GetProperty("pedidos");

        Assert.Equal(new[] { viajeDeA }, deA.EnumerateArray().Select(p => p.GetProperty("referencia").GetString()));
    }

    /// <summary>El viaje de A, pedido por B, es ajeno (403); sin sesión también; uno que no existe, 404.</summary>
    [Fact]
    public async Task El_viaje_de_otra_persona_es_ajeno()
    {
        var (viajeDeA, viajeDeB) = await ViajesAsync();

        Assert.Equal(403, Estado(await Controlador(SesionDe(OtraClave, CorreoDeB)).Seguimiento("viajes", viajeDeA, default)));
        Assert.Equal(403, Estado(await Controlador(SinSesion()).Seguimiento("viajes", viajeDeA, default)));
        Assert.Equal(404, Estado(await Controlador(SesionDe(OtraClave, CorreoDeB)).Seguimiento("viajes", "trip_no_existe", default)));

        var propio = Wire(await Controlador(SesionDe(MiClave, CorreoDeA)).Seguimiento("viajes", viajeDeA, default));
        Assert.Equal("confirmed", propio.GetProperty("etapaActual").GetString());
        Assert.Equal(
            new[] { "reservado", "paid", "confirmed", "upcoming", "completed" },
            propio.GetProperty("etapas").EnumerateArray().Select(e => e.GetProperty("clave").GetString()));

        var pendiente = Wire(await Controlador(SesionDe(OtraClave, CorreoDeB)).Seguimiento("viajes", viajeDeB, default));
        Assert.Equal("reservado", pendiente.GetProperty("etapaActual").GetString());
    }

    /// <summary>Un viaje cancelado lo dice en su propia etapa.</summary>
    [Fact]
    public async Task Un_viaje_cancelado_termina_en_cancelado()
    {
        var (viajeDeA, _) = await ViajesAsync();
        await _carrito.CancelOrderAsync(viajeDeA);

        var propio = Wire(await Controlador(SesionDe(MiClave, CorreoDeA)).Seguimiento("viajes", viajeDeA, default));

        Assert.Equal("cancelado", propio.GetProperty("estado").GetString());
        Assert.Equal("cancelado", propio.GetProperty("etapaActual").GetString());
    }

    /// <summary>Sin sesión, la lista no se lee (401), como «Mis viajes».</summary>
    [Fact]
    public async Task Sin_sesion_no_hay_viajes()
    {
        await ViajesAsync();

        Assert.Equal(401, Estado(await Controlador(SinSesion()).DelMiembro("viajes", default)));
    }

    private static IMemberAccessGate SesionDe(Guid clave, string correo)
    {
        var sesion = Substitute.For<IMemberAccessGate>();
        sesion.IsAuthenticated.Returns(true);
        sesion.CurrentMemberKey.Returns(clave);
        sesion.CurrentMemberEmail.Returns(correo);
        sesion.HasAnyRole(Arg.Any<string?>()).Returns(false);
        return sesion;
    }
}
