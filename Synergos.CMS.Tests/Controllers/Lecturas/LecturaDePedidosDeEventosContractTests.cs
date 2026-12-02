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
/// Las compras de entradas en las lecturas genéricas de pedidos (D-VERT-3.1b), con DOS personas: cada una ve sus
/// entradas y sólo las suyas —también dentro de una compra donde hay entradas de las dos—, y la compra de A no le da a B
/// ni la orden ni el QR.
/// </summary>
public sealed class LecturaDePedidosDeEventosContractTests
{
    private const string CorreoDeA = "ana@ejemplo.co";
    private const string CorreoDeB = "beto@ejemplo.co";
    private static readonly DateTimeOffset Hoy = new(2026, 11, 20, 18, 0, 0, TimeSpan.FromHours(-5));

    private static async Task<LecturaDePedidosController> ControladorAsync(IMemberAccessGate sesion)
    {
        var ledger = new EventTicketLedger();
        await ledger.SaveAsync(Compra("c-de-a", Hoy, Unidad("r1", "general", 180_000m, CorreoDeA), Unidad("r2", "general", 180_000m, CorreoDeA)));
        await ledger.SaveAsync(Compra("c-de-b", Hoy.AddHours(1), Unidad("r3", "vip", 420_000m, CorreoDeB)));
        // A compró dos y le dio una a B: cada quien ve la suya.
        await ledger.SaveAsync(Compra("c-compartida", Hoy.AddHours(2), Unidad("r4", "general", 180_000m, CorreoDeA), Unidad("r5", "vip", 420_000m, CorreoDeB)));

        var lectura = new LecturaDePedidosDeEventos(new EntradasDelAsistente(ledger), Substitute.For<IEventCatalogProvider>(), Precios());
        return new LecturaDePedidosController(new ILecturaDePedidos[] { lectura }, sesion)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    [Fact]
    public async Task Cada_persona_ve_sus_entradas_y_solo_las_suyas()
    {
        var deA = Wire(await (await ControladorAsync(SesionDe(MiClave, CorreoDeA))).DelMiembro("eventos", default)).GetProperty("pedidos");
        var deB = Wire(await (await ControladorAsync(SesionDe(OtraClave, CorreoDeB))).DelMiembro("eventos", default)).GetProperty("pedidos");

        Assert.Equal(new[] { "c-de-a", "c-compartida" }, deA.EnumerateArray().Select(p => p.GetProperty("referencia").GetString()));
        Assert.Equal(new[] { "c-de-b", "c-compartida" }, deB.EnumerateArray().Select(p => p.GetProperty("referencia").GetString()));

        var compartidaDeA = deA[1];
        Assert.Equal(new[] { "r4" }, compartidaDeA.GetProperty("lineas").EnumerateArray().Select(l => l.GetProperty("id").GetString()));
        Assert.Equal(180_000m, compartidaDeA.GetProperty("total").GetProperty("monto").GetDecimal());
        Assert.Equal(new[] { "r5" }, deB[1].GetProperty("lineas").EnumerateArray().Select(l => l.GetProperty("id").GetString()));
    }

    /// <summary>
    /// La compra de A, pedida por B, es ajena (403); sin sesión también. Y nada de lo que B recibe trae la orden de A, el
    /// correo de A ni un QR: la lectura no tiene QR que dar.
    /// </summary>
    [Fact]
    public async Task La_compra_de_A_no_le_da_a_B_ni_la_orden_ni_el_QR()
    {
        Assert.Equal(403, Estado(await (await ControladorAsync(SesionDe(OtraClave, CorreoDeB))).Seguimiento("eventos", "c-de-a", default)));
        Assert.Equal(403, Estado(await (await ControladorAsync(SinSesion())).Seguimiento("eventos", "c-de-a", default)));
        Assert.Equal(404, Estado(await (await ControladorAsync(SesionDe(OtraClave, CorreoDeB))).Seguimiento("eventos", "no-existe", default)));

        var deB = Wire(await (await ControladorAsync(SesionDe(OtraClave, CorreoDeB))).DelMiembro("eventos", default)).GetRawText();
        var compartidaParaB = Wire(await (await ControladorAsync(SesionDe(OtraClave, CorreoDeB))).Seguimiento("eventos", "c-compartida", default)).GetRawText();
        foreach (var json in new[] { deB, compartidaParaB })
        {
            Assert.DoesNotContain("c-de-a", json, StringComparison.Ordinal);
            Assert.DoesNotContain(CorreoDeA, json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"qr", json, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task El_seguimiento_dice_si_la_compra_esta_confirmada_o_si_ya_ingresaron()
    {
        var seguimiento = Wire(await (await ControladorAsync(SesionDe(MiClave, CorreoDeA))).Seguimiento("eventos", "c-de-a", default));

        Assert.Equal("confirmada", seguimiento.GetProperty("etapaActual").GetString());
        Assert.Equal(new[] { "hecha", "actual", "pendiente" },
            seguimiento.GetProperty("etapas").EnumerateArray().Select(e => e.GetProperty("estado").GetString()));
    }

    /// <summary>
    /// El cambio del núcleo es SUPERSET: una lectura que sólo sabe leer por la clave —la de la Tienda— la recibe de la
    /// sesión, como antes, por la implementación por defecto.
    /// </summary>
    [Fact]
    public async Task Una_lectura_que_lee_por_la_clave_la_recibe_de_la_sesion()
    {
        var porClave = new SoloPorClave();
        var controlador = new LecturaDePedidosController(new ILecturaDePedidos[] { porClave }, SesionDe(MiClave, CorreoDeA))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var pedidos = Wire(await controlador.DelMiembro("prueba", default)).GetProperty("pedidos");

        Assert.Equal(MiClave, porClave.Leida);
        Assert.Equal("p-1", pedidos[0].GetProperty("referencia").GetString());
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

    private static PersistedEventOrder Compra(string referencia, DateTimeOffset cuando, params PersistedEventUnit[] unidades)
        => new(referencia, "evt-festival", "pago-" + referencia, unidades.Sum(u => u.Price), "COP", unidades, cuando)
        {
            Status = EventOrderStatus.Confirmed,
        };

    private static PersistedEventUnit Unidad(string reserva, string localidad, decimal precio, string portador)
        => new(localidad, localidad == "vip" ? "VIP" : "General", null, precio, "COP", "Asistente", portador, null, reserva);

    /// <summary>Una lectura que sólo implementa la lectura por clave, como la Tienda.</summary>
    private sealed class SoloPorClave : ILecturaDePedidos
    {
        public Guid? Leida { get; private set; }

        public string Vertical => "prueba";

        public Task<IReadOnlyList<PedidoDelMiembro>> DelMiembroAsync(Guid miembro, CancellationToken cancellationToken = default)
        {
            Leida = miembro;
            var cero = new Precio(0m, "COP", "$ 0");
            return Task.FromResult<IReadOnlyList<PedidoDelMiembro>>([new PedidoDelMiembro("p-1", "1", "pagado", default, cero, [])]);
        }

        public Task<LecturaPorReferencia<SeguimientoDelPedido>> SeguimientoAsync(
            string referencia, IMemberAccessGate sesion, CancellationToken cancellationToken = default)
            => Task.FromResult(LecturaPorReferencia.NoExiste<SeguimientoDelPedido>());
    }
}
