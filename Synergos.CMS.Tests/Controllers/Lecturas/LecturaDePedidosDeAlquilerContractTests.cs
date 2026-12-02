using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services;
using Synergos.CMS.Web.Services.Lecturas;
using static Synergos.CMS.Tests.Controllers.Lecturas.LecturasDePrueba;

namespace Synergos.CMS.Tests.Controllers.Lecturas;

/// <summary>
/// «Mis alquileres» en las lecturas genéricas de pedidos (D-VERT-3.1b), con DOS personas: cada una ve sólo lo suyo, y el
/// contrato de la otra NO EXISTE para ella —la regla de la app, que contesta 404 para que un id no se tantee—, salvo para
/// el personal.
/// </summary>
public sealed class LecturaDePedidosDeAlquilerContractTests
{
    private static readonly DateTimeOffset Emitido = new(2026, 11, 20, 9, 0, 0, TimeSpan.FromHours(-5));

    private static async Task<LecturaDePedidosController> ControladorAsync(IMemberAccessGate sesion, params RentalAgreement[] contratos)
    {
        var ledger = new EquipmentAgreementLedger(new InMemoryJsonEntityStore());
        foreach (var contrato in contratos)
        {
            await ledger.RecordAsync(contrato);
        }

        var emisor = new EquipmentAgreementIssuer(ledger, null, TimeProvider.System);
        var puerta = Substitute.For<IOptionsMonitor<PuertaSettings>>();
        puerta.CurrentValue.Returns(new PuertaSettings());
        var artefacto = new ArtefactoDeAlquiler(Substitute.For<IHttpClientFactory>(), ledger, emisor, new StubEquipmentCatalogProvider(),
            puerta, NullLogger<ArtefactoDeAlquiler>.Instance, hayDestino: false);
        var lectura = new LecturaDePedidosDeAlquiler(new AlquileresDelCliente(ledger, artefacto), Precios());
        return new LecturaDePedidosController(new ILecturaDePedidos[] { lectura }, sesion)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    [Fact]
    public async Task Cada_persona_ve_solo_sus_alquileres()
    {
        var contratos = new[] { Contrato("alq-mio", MiClave), Contrato("alq-otro", OtraClave) };

        var mios = Wire(await (await ControladorAsync(Sesion(clave: MiClave), contratos)).DelMiembro("alquiler", default)).GetProperty("pedidos");
        var suyos = Wire(await (await ControladorAsync(Sesion(clave: OtraClave), contratos)).DelMiembro("alquiler", default)).GetProperty("pedidos");

        Assert.Equal(new[] { "alq-mio" }, mios.EnumerateArray().Select(p => p.GetProperty("referencia").GetString()));
        Assert.Equal(new[] { "alq-otro" }, suyos.EnumerateArray().Select(p => p.GetProperty("referencia").GetString()));
        var linea = mios[0].GetProperty("lineas")[0];
        Assert.Equal("Andamio multidireccional 2 m", linea.GetProperty("titulo").GetString());
        Assert.Equal(2, linea.GetProperty("cantidad").GetInt32());
        Assert.Equal(76_000m, mios[0].GetProperty("total").GetProperty("monto").GetDecimal());
    }

    /// <summary>
    /// El contrato de A, pedido por B, no existe para B (404, como en la app); sin sesión tampoco; el personal sí lo lee.
    /// </summary>
    [Fact]
    public async Task El_contrato_de_otra_persona_no_existe_para_ella_salvo_para_el_personal()
    {
        var contratos = new[] { Contrato("alq-mio", MiClave) };

        Assert.Equal(404, Estado(await (await ControladorAsync(Sesion(clave: OtraClave), contratos)).Seguimiento("alquiler", "alq-mio", default)));
        Assert.Equal(404, Estado(await (await ControladorAsync(SinSesion(), contratos)).Seguimiento("alquiler", "alq-mio", default)));

        var delPersonal = Wire(await (await ControladorAsync(Sesion(clave: OtraClave, personal: true), contratos)).Seguimiento("alquiler", "alq-mio", default));
        Assert.Equal("reservado", delPersonal.GetProperty("estado").GetString());
    }

    [Fact]
    public async Task Una_devolucion_declarada_es_la_etapa_actual_y_devuelto_queda_pendiente()
    {
        var declarado = Contrato("alq-mio", MiClave) with { Estado = RentalState.Declared, DeclaradaUtc = Emitido.AddDays(3) };

        var seguimiento = Wire(await (await ControladorAsync(Sesion(clave: MiClave), declarado)).Seguimiento("alquiler", "alq-mio", default));

        Assert.Equal("devolucion_declarada", seguimiento.GetProperty("estado").GetString());
        Assert.Equal("devolucion_declarada", seguimiento.GetProperty("etapaActual").GetString());
        var etapas = seguimiento.GetProperty("etapas").EnumerateArray().ToList();
        Assert.Equal(new[] { "hecha", "actual", "pendiente" }, etapas.Select(e => e.GetProperty("estado").GetString()));
        Assert.Equal(JsonValueKind.Null, etapas[2].GetProperty("fecha").ValueKind);
    }

    private static RentalAgreement Contrato(string id, Guid quien) => new(
        RentalId: id, RenterId: quien.ToString("N"), EquipmentId: "andamio-multidireccional-2m",
        EquipmentName: "Andamio multidireccional 2 m", Quantity: 2, Start: new DateOnly(2026, 11, 21), End: new DateOnly(2026, 11, 22),
        RentalTotal: 76_000m, DepositHeld: 250_000m, Currency: "COP", IssuedUtc: Emitido, Seal: "sello");
}
