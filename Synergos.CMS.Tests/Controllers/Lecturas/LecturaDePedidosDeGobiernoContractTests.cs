using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services.Gobierno;
using Synergos.CMS.Web.Services.Lecturas;
using static Synergos.CMS.Tests.Controllers.Lecturas.LecturasDePrueba;

namespace Synergos.CMS.Tests.Controllers.Lecturas;

/// <summary>
/// La carpeta del ciudadano en las lecturas genéricas de pedidos (D-VERT-3.1b): con DOS personas. Cada una ve sólo lo
/// suyo; el expediente de la otra es ajeno, salvo para el personal que lee cualquiera; y sin sesión no se lee.
/// </summary>
public sealed class LecturaDePedidosDeGobiernoContractTests
{
    private static readonly DateTimeOffset Radicado = new(2026, 11, 20, 10, 0, 0, TimeSpan.FromHours(-5));

    private static LecturaDePedidosController Controlador(IMemberAccessGate sesion)
    {
        var expedientes = new Expedientes(
            Expediente("exp-mio", "RAD-001", MiClave),
            Expediente("exp-otro", "RAD-002", OtraClave));
        var lectura = new LecturaDePedidosDeGobierno(new SolicitudesDelCiudadano(expedientes), expedientes, Precios());
        return new LecturaDePedidosController(new ILecturaDePedidos[] { lectura }, sesion)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    [Fact]
    public async Task Cada_persona_ve_solo_sus_solicitudes()
    {
        var mias = Wire(await Controlador(Sesion(clave: MiClave)).DelMiembro("gobierno", default)).GetProperty("pedidos");
        var suyas = Wire(await Controlador(Sesion(clave: OtraClave)).DelMiembro("gobierno", default)).GetProperty("pedidos");

        Assert.Equal(new[] { "exp-mio" }, mias.EnumerateArray().Select(p => p.GetProperty("referencia").GetString()));
        Assert.Equal(new[] { "exp-otro" }, suyas.EnumerateArray().Select(p => p.GetProperty("referencia").GetString()));
        var linea = mias[0].GetProperty("lineas")[0];
        Assert.Equal("Licencia de construcción", linea.GetProperty("titulo").GetString());
        Assert.Equal("tram-licencia", linea.GetProperty("elementoId").GetString());
        Assert.False(linea.GetProperty("puedeDevolverse").GetBoolean());
        Assert.Equal(65_500m, mias[0].GetProperty("total").GetProperty("monto").GetDecimal());
    }

    /// <summary>
    /// El expediente de A, pedido por B, es ajeno (el mismo 403 de la carpeta); el personal que lee cualquiera lo lee; y
    /// sin sesión tampoco se lee, porque el radicado no es una credencial.
    /// </summary>
    [Fact]
    public async Task El_expediente_de_otra_persona_es_ajeno_salvo_para_el_personal()
    {
        Assert.Equal(403, Estado(await Controlador(Sesion(clave: OtraClave)).Seguimiento("gobierno", "exp-mio", default)));
        Assert.Equal(403, Estado(await Controlador(SinSesion()).Seguimiento("gobierno", "exp-mio", default)));
        Assert.Equal(404, Estado(await Controlador(Sesion(clave: OtraClave)).Seguimiento("gobierno", "no-existe", default)));

        var delPersonal = Wire(await Controlador(Sesion(clave: OtraClave, personal: true)).Seguimiento("gobierno", "exp-mio", default));
        Assert.Equal("RAD-001", delPersonal.GetProperty("numero").GetString());
    }

    [Fact]
    public async Task El_seguimiento_es_la_linea_de_tiempo_y_un_hito_pendiente_va_sin_fecha()
    {
        var seguimiento = Wire(await Controlador(Sesion(clave: MiClave)).Seguimiento("gobierno", "exp-mio", default));

        Assert.Equal("revision", seguimiento.GetProperty("etapaActual").GetString());
        var etapas = seguimiento.GetProperty("etapas").EnumerateArray().ToList();
        Assert.Equal(new[] { "hecha", "actual", "pendiente" }, etapas.Select(e => e.GetProperty("estado").GetString()));
        Assert.Equal(JsonValueKind.Null, etapas[2].GetProperty("fecha").ValueKind);
    }

    private static CaseDetail Expediente(string id, string radicado, Guid dueno) => new(
        CaseId: id, Radicado: radicado, TramiteId: "tram-licencia", TramiteName: "Licencia de construcción",
        Citizen: new GovCitizen("Ciudadana", "c@ejemplo.co", MemberKey: dueno), FormData: new Dictionary<string, string>(),
        Documents: [], Status: CaseStatus.EnRevision, CurrentStage: "revision", Priority: CasePriority.Normal, SlaDaysLeft: 5,
        FeeMinor: 65_500m, Currency: "COP", RadicadoAt: Radicado,
        Timeline:
        [
            new CaseTimelineEntry("radicado", "Radicado", Radicado, "done", "Recibido"),
            new CaseTimelineEntry("revision", "En revisión", Radicado.AddDays(1), "current", string.Empty),
            new CaseTimelineEntry("decision", "Decisión", Radicado, "pending", string.Empty),
        ],
        Decision: null);

    /// <summary>El seguimiento de expedientes de mentira: dos expedientes, de dos dueños.</summary>
    private sealed class Expedientes(params CaseDetail[] expedientes) : ICaseTrackingProvider
    {
        public Task<CaseDetail?> GetCaseAsync(string caseId, CancellationToken cancellationToken = default)
            => Task.FromResult(expedientes.FirstOrDefault(e => e.CaseId == caseId));

        public Task<IReadOnlyList<CaseInboxItem>> ListForMemberAsync(Guid memberKey, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CaseInboxItem>>(expedientes
                .Where(e => e.Citizen.MemberKey == memberKey)
                .Select(e => new CaseInboxItem(e.CaseId, e.Radicado, e.TramiteName, e.Citizen.Name, e.Status, e.CurrentStage,
                    e.Priority, e.SlaDaysLeft, e.RadicadoAt, e.FeeMinor))
                .ToList());

        public Task<IReadOnlyList<CaseInboxItem>> GetQueueAsync(string? agency, string? status, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CaseInboxItem>>([]);
    }
}
