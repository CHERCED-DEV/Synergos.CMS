using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services.Lecturas;
using static Synergos.CMS.Tests.Controllers.Lecturas.LecturasDePrueba;

namespace Synergos.CMS.Tests.Controllers.Lecturas;

/// <summary>
/// «Mis visitas» en las lecturas genéricas de pedidos (D-VERT-3.1b), con DOS personas: cada una ve sus visitas y sólo
/// las suyas, y la de A, pedida por B, es ajena. Una visita no se cobra, y el teléfono de quien agenda no sale.
/// </summary>
public sealed class LecturaDePedidosDePropiedadesContractTests
{
    private const string CorreoDeA = "ana@ejemplo.co";
    private const string CorreoDeB = "beto@ejemplo.co";
    private static readonly DateTimeOffset Manana = new(2026, 12, 3, 10, 0, 0, TimeSpan.FromHours(-5));

    private static async Task<LecturaDePedidosController> ControladorAsync(IMemberAccessGate sesion)
    {
        var visitas = new RealtyVisitLedger();
        await visitas.RecordAsync("v-de-a", "apto-poblado", "s1", Manana, new VisitContact("Ana", CorreoDeA, "3001234567"), "confirmed");
        await visitas.RecordAsync("v-de-b", "casa-cedritos", "s2", Manana.AddHours(2), new VisitContact("Beto", CorreoDeB), "confirmed");

        var lectura = new LecturaDePedidosDePropiedades(visitas, Substitute.For<IPropertyCatalogProvider>(), Precios());
        return new LecturaDePedidosController(new ILecturaDePedidos[] { lectura }, sesion)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    [Fact]
    public async Task Cada_persona_ve_solo_sus_visitas_sin_cobro()
    {
        var deA = Wire(await (await ControladorAsync(SesionDe(MiClave, CorreoDeA))).DelMiembro("propiedades", default)).GetProperty("pedidos");
        var deB = Wire(await (await ControladorAsync(SesionDe(OtraClave, CorreoDeB))).DelMiembro("propiedades", default)).GetProperty("pedidos");

        Assert.Equal(new[] { "v-de-a" }, deA.EnumerateArray().Select(p => p.GetProperty("referencia").GetString()));
        Assert.Equal(new[] { "v-de-b" }, deB.EnumerateArray().Select(p => p.GetProperty("referencia").GetString()));
        Assert.Equal(0m, deA[0].GetProperty("total").GetProperty("monto").GetDecimal());
        Assert.DoesNotContain("3001234567", deA.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>La visita de A, pedida por B, es ajena (403); sin sesión también; una que no existe, 404.</summary>
    [Fact]
    public async Task La_visita_de_otra_persona_es_ajena()
    {
        Assert.Equal(403, Estado(await (await ControladorAsync(SesionDe(OtraClave, CorreoDeB))).Seguimiento("propiedades", "v-de-a", default)));
        Assert.Equal(403, Estado(await (await ControladorAsync(SinSesion())).Seguimiento("propiedades", "v-de-a", default)));
        Assert.Equal(404, Estado(await (await ControladorAsync(SesionDe(OtraClave, CorreoDeB))).Seguimiento("propiedades", "no-existe", default)));

        var propia = Wire(await (await ControladorAsync(SesionDe(MiClave, CorreoDeA))).Seguimiento("propiedades", "v-de-a", default));
        Assert.Equal("visita", propia.GetProperty("etapaActual").GetString());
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
