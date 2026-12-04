using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services;
using Synergos.CMS.Web.Services.Puerta;

namespace Synergos.CMS.Tests.Controllers;

/// <summary>
/// La agenda del día de Booking del lado del CMS (011-booking-reserva, D-011-R3): el canal en vivo <c>reservas:agenda</c>,
/// cerrado salvo para el rol del personal; los nombres, sólo para él y sólo el nombre; y el aviso en vivo que declara la
/// puerta al confirmar y al cancelar, sin datos de la persona.
/// </summary>
public sealed class AgendaDeReservasTests
{
    private readonly IMemberAccessGate _gate = Substitute.For<IMemberAccessGate>();
    private readonly SseRealtimeHub _hub = new(NullLogger<SseRealtimeHub>.Instance);

    private static IOptionsMonitor<PuertaSettings> Puerta(params string[] roles)
    {
        var opciones = Substitute.For<IOptionsMonitor<PuertaSettings>>();
        var ajustes = new PuertaSettings();
        ajustes.Flujos[RealtimeController.FlujoDeLaAgenda] = new FlujoDeLaPuertaSettings { Acceso = "Personal", Roles = [.. roles] };
        opciones.CurrentValue.Returns(ajustes);
        return opciones;
    }

    private RealtimeController Canal(IOptionsMonitor<PuertaSettings>? puerta) =>
        new(_hub, _gate, NullLogger<RealtimeController>.Instance, puerta)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

    private static CancellationToken Cortado()
    {
        var cts = new CancellationTokenSource();
        cts.Cancel();
        return cts.Token;
    }

    // ── El canal ────────────────────────────────────────────────────────────

    [Fact]
    public async Task El_canal_de_la_agenda_sin_sesion_es_401_y_no_suscribe()
    {
        var sut = Canal(Puerta("admin"));
        await sut.Stream(RealtimeController.ReservasAgendaCanal, Cortado());
        Assert.Equal(StatusCodes.Status401Unauthorized, sut.Response.StatusCode);
        Assert.Equal(0, _hub.SubscriberCount(RealtimeController.ReservasAgendaCanal));
    }

    [Fact]
    public async Task El_canal_de_la_agenda_sin_el_rol_del_personal_queda_cerrado()
    {
        _gate.IsAuthenticated.Returns(true);
        _gate.HasAnyRole(Arg.Any<string?>()).Returns(false);
        var sut = Canal(Puerta("admin"));
        await sut.Stream(RealtimeController.ReservasAgendaCanal, Cortado());
        Assert.Equal(StatusCodes.Status403Forbidden, sut.Response.StatusCode);
    }

    [Fact]
    public async Task El_personal_abre_el_canal_de_la_agenda_con_los_roles_de_la_puerta()
    {
        _gate.IsAuthenticated.Returns(true);
        _gate.HasAnyRole("admin").Returns(true);
        var sut = Canal(Puerta("admin"));
        await sut.Stream(RealtimeController.ReservasAgendaCanal, Cortado());
        Assert.Equal("text/event-stream", sut.Response.ContentType);
        _gate.Received().HasAnyRole("admin");
    }

    [Theory]
    [InlineData("reservas:agenda:otra")]
    [InlineData("reservas:agendas")]
    [InlineData("Reservas:agenda")]
    public async Task Un_canal_que_se_parece_al_de_la_agenda_no_se_abre(string canal)
    {
        _gate.IsAuthenticated.Returns(true);
        _gate.HasAnyRole(Arg.Any<string?>()).Returns(true);
        var sut = Canal(Puerta("admin"));
        await sut.Stream(canal, Cortado());
        Assert.Equal(StatusCodes.Status403Forbidden, sut.Response.StatusCode);
    }

    [Fact]
    public async Task Sin_roles_declarados_ni_configuracion_el_canal_queda_cerrado_aun_para_el_admin()
    {
        _gate.IsAuthenticated.Returns(true);
        _gate.HasAnyRole(Arg.Any<string?>()).Returns(true);
        var sinRoles = Canal(Puerta());
        var sinConfiguracion = Canal(null);
        await sinRoles.Stream(RealtimeController.ReservasAgendaCanal, Cortado());
        await sinConfiguracion.Stream(RealtimeController.ReservasAgendaCanal, Cortado());
        Assert.Equal(StatusCodes.Status403Forbidden, sinRoles.Response.StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, sinConfiguracion.Response.StatusCode);
    }

    // ── Los nombres ─────────────────────────────────────────────────────────

    private static readonly Guid Ana = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Luis = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private AgendaDeReservasController Nombres(IOptionsMonitor<PuertaSettings> puerta)
    {
        var nombres = Substitute.For<INombresDeMiembros>();
        nombres.De(Arg.Any<IEnumerable<Guid>>()).Returns(c => ((IEnumerable<Guid>)c[0]).Where(g => g == Ana)
            .ToDictionary(g => g, _ => "Ana María"));
        return new AgendaDeReservasController(_gate, nombres, puerta);
    }

    [Fact]
    public void Los_nombres_sin_sesion_son_401_y_sin_el_rol_403()
    {
        Assert.Equal(StatusCodes.Status401Unauthorized, Assert.IsType<StatusCodeResult>(Nombres(Puerta("admin")).Nombres($"{Ana:n}")).StatusCode);
        _gate.IsAuthenticated.Returns(true);
        _gate.HasAnyRole(Arg.Any<string?>()).Returns(false);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<StatusCodeResult>(Nombres(Puerta("admin")).Nombres($"{Ana:n}")).StatusCode);
    }

    [Fact]
    public void El_personal_lee_solo_el_nombre_de_las_claves_que_existen()
    {
        _gate.IsAuthenticated.Returns(true);
        _gate.HasAnyRole("admin").Returns(true);

        var r = Assert.IsType<OkObjectResult>(Nombres(Puerta("admin")).Nombres($"{Ana:n},{Luis:n},no-es-clave"));

        var nombres = JsonDocument.Parse(JsonSerializer.Serialize(r.Value)).RootElement.GetProperty("nombres");
        var unico = Assert.Single(nombres.EnumerateObject());
        Assert.Equal((Ana.ToString("n"), "Ana María"), (unico.Name, unico.Value.GetString()));
    }

    // ── El aviso en vivo que declara la puerta ──────────────────────────────

    private static PuertaSettings LaComiteada()
    {
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (raiz is not null && !File.Exists(Path.Combine(raiz.FullName, "Synergos.CMS.sln"))) raiz = raiz.Parent;
        return new ConfigurationBuilder().AddJsonFile(Path.Combine(raiz!.FullName, "Synergos.CMS.Web", "appsettings.json")).Build()
            .GetSection(PuertaSettings.Seccion).Get<PuertaSettings>()!;
    }

    [Theory]
    [InlineData("reservas.servicio", "cerrar", "confirmada")]
    [InlineData("reservas.cancelacion", "abrir", "cancelada")]
    public async Task Confirmar_y_cancelar_avisan_en_el_canal_de_la_agenda_sin_datos_de_la_persona(string flujo, string operacion, string evento)
    {
        var realtime = Substitute.For<IRealtimeNotifier>();
        var aviso = new AvisoEnVivoDeLaPuerta(realtime, NullLogger<AvisoEnVivoDeLaPuerta>.Instance);
        var cuerpo = Encoding.UTF8.GetBytes("""{"id":"rs-1","datos":{"servicio":{"kind":"reservas.servicio","id":"s-1"},"total":{"amount":1,"currency":"COP"}}}""");

        await aviso.PublicarAsync(flujo, LaComiteada().Flujos[flujo], operacion, new Dictionary<string, string>(), cuerpo, CancellationToken.None);

        await realtime.Received(1).PublishAsync(RealtimeController.ReservasAgendaCanal, evento,
            Arg.Is<string>(p => !p.Contains("correo", StringComparison.Ordinal) && !p.Contains('@')), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void La_agenda_es_del_personal_en_la_puerta_con_roles_declarados()
    {
        var agenda = LaComiteada().Flujos[RealtimeController.FlujoDeLaAgenda];
        Assert.Equal("Personal", agenda.Acceso);
        Assert.Contains(agenda.Roles, r => !string.IsNullOrWhiteSpace(r));
    }
}
