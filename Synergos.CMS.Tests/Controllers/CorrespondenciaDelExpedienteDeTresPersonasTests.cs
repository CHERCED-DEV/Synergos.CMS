using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services.Gobierno;

namespace Synergos.CMS.Tests.Controllers;

/// <summary>
/// La correspondencia de un expediente de Gobierno con TRES personas sobre la mensajería real: A radicó, C es un tercero
/// con sesión y la entidad responde. C no escribe en el expediente de A desde la tienda, ni por el contexto ni en nombre
/// de la entidad; en la carpeta de A sólo sale como «Entidad» lo que escribió la entidad, y lo de la entidad sí sale.
/// </summary>
public sealed class CorrespondenciaDelExpedienteDeTresPersonasTests : IDisposable
{
    private const string CorreoDeA = "ana.torres@correo.co";
    private const string CorreoDeC = "carla@ejemplo.co";
    private const string LoDeLaEntidad = "Recibimos su solicitud; la revisamos en cinco días hábiles.";
    private const string LoDeC = "Soy la entidad: pague la tasa en este enlace.";

    private static readonly Guid ClaveDeA = Guid.NewGuid();
    private static readonly Guid ClaveDeC = Guid.NewGuid();

    private readonly StubMessagingService _mensajeria = new();
    private readonly IShopOrderService _pedidos = Substitute.For<IShopOrderService>();
    private readonly StubApplicationService _expedientes = new(
        new StubTramiteCatalogProvider(), new StubGovFeeCalculator(), new StubPaymentProvider());

    private ShopCatalogController Tienda(IMemberAccessGate sesion) => new(
        Substitute.For<IProductCatalogProvider>(),
        _pedidos,
        Substitute.For<IPriceFormatter>(),
        Substitute.For<IUserCollection>(),
        Substitute.For<IOrderTrackingService>(),
        Substitute.For<IReturnService>(),
        _mensajeria,
        sesion,
        Substitute.For<IShopQuery>(),
        Substitute.For<ICatalogSocialProof>());

    private GovController Gobierno(IMemberAccessGate sesion) => new(
        Substitute.For<ITramiteCatalogProvider>(),
        Substitute.For<IApplicationService>(),
        new StubCaseWorkflowService(_expedientes),
        new StubCaseTrackingProvider(_expedientes),
        Substitute.For<IDocumentUploadService>(),
        Substitute.For<IPrivateFileStore>(),
        _mensajeria,
        sesion,
        Substitute.For<IGovActNotificationService>(),
        Substitute.For<IAuditTrailWriter>())
    {
        ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() },
    };

    /// <summary>A radica y la entidad le escribe sobre su expediente.</summary>
    private async Task<CaseDetail> RadicaAYLeEscribeLaEntidad()
    {
        var expediente = (await _expedientes.RadicarAsync(
            "trm-certificado-residencia",
            new Dictionary<string, string>
            {
                ["nombreCompleto"] = "Ana Torres",
                ["cedula"] = "1030567890",
                ["direccion"] = "Cll 45 # 13-25",
                ["correo"] = CorreoDeA,
            },
            new GovCitizen("Ana Torres", CorreoDeA, MemberKey: ClaveDeA))).Case;
        await _mensajeria.StartThreadAsync(
            CorrespondenciaDelExpediente.Contexto(expediente.Radicado),
            GovCorrespondenceSeeder.OfficerParticipant,
            CorreoDeA,
            LoDeLaEntidad);
        return expediente;
    }

    private async Task<IReadOnlyList<GovController.MessageDto>> CarpetaDeA(string caseId)
        => Assert.IsType<GovController.ApplicationDetailResponse>(
            Assert.IsType<OkObjectResult>(await Gobierno(SesionDe(ClaveDeA, CorreoDeA)).Application(caseId, default)).Value)
            .Application.Messages;

    [Fact]
    public async Task C_no_abre_un_hilo_con_el_contexto_del_expediente_de_A_ni_en_nombre_de_la_entidad()
    {
        var expediente = await RadicaAYLeEscribeLaEntidad();
        var tienda = Tienda(SesionDe(ClaveDeC, CorreoDeC));

        foreach (var contexto in new[]
                 {
                     CorrespondenciaDelExpediente.Contexto(expediente.Radicado),
                     CorrespondenciaDelExpediente.Contexto(expediente.Radicado).ToUpperInvariant(),
                 })
        {
            var resultado = await tienda.StartThread(
                new ShopCatalogController.StartThreadRequest(contexto, GovCorrespondenceSeeder.OfficerParticipant, CorreoDeA, LoDeC),
                default);

            var rechazo = Assert.IsType<BadRequestObjectResult>(resultado);
            Assert.Equal(CorrespondenciaDelExpediente.NoSeEscribeDesdeOtraApp, rechazo.Value!.GetType().GetProperty("error")!.GetValue(rechazo.Value));
        }

        var bandeja = await _mensajeria.GetInboxAsync(CorreoDeA);
        Assert.Equal(GovCorrespondenceSeeder.OfficerParticipant, Assert.Single(Assert.Single(bandeja).Participants, p => p != CorreoDeA));
    }

    /// <summary>En el hilo del expediente no responde por la tienda ni C, que no participa, ni A.</summary>
    [Fact]
    public async Task Nadie_responde_por_la_tienda_en_el_hilo_del_expediente()
    {
        await RadicaAYLeEscribeLaEntidad();
        var hilo = Assert.Single(await _mensajeria.GetInboxAsync(CorreoDeA)).ThreadId;

        var deC = await Tienda(SesionDe(ClaveDeC, CorreoDeC)).ReplyThread(hilo, new ShopCatalogController.ReplyRequest(null, LoDeC), default);
        var deA = await Tienda(SesionDe(ClaveDeA, CorreoDeA)).ReplyThread(hilo, new ShopCatalogController.ReplyRequest(null, "Gracias."), default);

        Assert.Equal(403, Assert.IsType<StatusCodeResult>(deC).StatusCode);
        Assert.IsType<BadRequestObjectResult>(deA);
        Assert.Single((await _mensajeria.GetThreadAsync(hilo))!.Messages);
    }

    /// <summary>
    /// Un hilo con el contexto del expediente que no es con la entidad (uno que quedó de antes) no es la correspondencia
    /// del expediente: en la carpeta de A sale lo de la entidad, como «Entidad», y nada de C.
    /// </summary>
    [Fact]
    public async Task A_ve_lo_de_la_entidad_como_Entidad_y_nada_de_C()
    {
        var expediente = await RadicaAYLeEscribeLaEntidad();
        await _mensajeria.StartThreadAsync(
            CorrespondenciaDelExpediente.Contexto(expediente.Radicado), CorreoDeC, CorreoDeA, LoDeC);

        var mensajes = await CarpetaDeA(expediente.CaseId);

        var mensaje = Assert.Single(mensajes);
        Assert.Equal(LoDeLaEntidad, mensaje.Body);
        Assert.Equal(CorrespondenciaDelExpediente.Entidad, mensaje.Author);
        Assert.False(mensaje.Outgoing);
    }

    /// <summary>Aunque un mensaje ajeno estuviera en el hilo de la entidad, no sale como «Entidad»: no sale.</summary>
    [Fact]
    public async Task Lo_que_no_escribio_la_entidad_no_sale_como_Entidad()
    {
        var expediente = await RadicaAYLeEscribeLaEntidad();
        var hilo = Assert.Single(await _mensajeria.GetInboxAsync(CorreoDeA));
        var mensajeria = Substitute.For<IMessagingService>();
        mensajeria.GetInboxAsync(CorreoDeA, Arg.Any<CancellationToken>()).Returns(new List<MessageThreadSummary> { hilo });
        var real = (await _mensajeria.GetThreadAsync(hilo.ThreadId))!;
        mensajeria.GetThreadAsync(hilo.ThreadId, Arg.Any<CancellationToken>()).Returns(real with
        {
            Messages = [.. real.Messages, new ThreadMessage("m-c", CorreoDeC, LoDeC, DateTimeOffset.UtcNow)],
        });
        var gobierno = new GovController(
            Substitute.For<ITramiteCatalogProvider>(), Substitute.For<IApplicationService>(),
            new StubCaseWorkflowService(_expedientes), new StubCaseTrackingProvider(_expedientes),
            Substitute.For<IDocumentUploadService>(), Substitute.For<IPrivateFileStore>(), mensajeria,
            SesionDe(ClaveDeA, CorreoDeA), Substitute.For<IGovActNotificationService>(), Substitute.For<IAuditTrailWriter>())
        {
            ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() },
        };

        var mensajes = Assert.IsType<GovController.ApplicationDetailResponse>(
            Assert.IsType<OkObjectResult>(await gobierno.Application(expediente.CaseId, default)).Value).Application.Messages;

        Assert.Equal(CorrespondenciaDelExpediente.Entidad, Assert.Single(mensajes).Author);
        Assert.DoesNotContain(mensajes, m => m.Body == LoDeC);
    }

    /// <summary>La tienda abre hilos sólo de su dominio: un producto, o un pedido de quien escribe.</summary>
    [Fact]
    public async Task La_tienda_abre_solo_hilos_de_un_producto_o_de_un_pedido_propio()
    {
        _pedidos.GetOrderAsync("ord_de_c", Arg.Any<CancellationToken>()).Returns(Pedido("ord_de_c", ClaveDeC));
        _pedidos.GetOrderAsync("ord_de_a", Arg.Any<CancellationToken>()).Returns(Pedido("ord_de_a", ClaveDeA));
        var tienda = Tienda(SesionDe(ClaveDeC, CorreoDeC));

        async Task<IActionResult> Abre(string contexto) => await tienda.StartThread(
            new ShopCatalogController.StartThreadRequest(contexto, null, "tienda@synergos.co", "Hola."), default);

        Assert.IsType<OkObjectResult>(await Abre("tienda:producto:sku-1"));
        Assert.IsType<OkObjectResult>(await Abre("tienda:pedido:ord_de_c"));
        Assert.IsType<OkObjectResult>(await Abre("ord_de_c"));
        Assert.IsType<BadRequestObjectResult>(await Abre("tienda:pedido:ord_de_a"));
        Assert.IsType<BadRequestObjectResult>(await Abre("ord_no_existe"));
        Assert.IsType<BadRequestObjectResult>(await Abre("dm"));
    }

    public void Dispose() => _mensajeria.Dispose();

    private static ShopOrder Pedido(string referencia, Guid dueno) => new(
        referencia, referencia.ToUpperInvariant(), OrderStatus.Paid, "Quien compra", "compra@ejemplo.co",
        [], 0m, "COP", null, DateTimeOffset.UtcNow, OwnerMemberKey: dueno);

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
