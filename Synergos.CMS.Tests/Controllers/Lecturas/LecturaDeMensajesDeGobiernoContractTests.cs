using System.Text.Json;
using NSubstitute;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services.Gobierno;
using Synergos.CMS.Web.Services.Lecturas;
using static Synergos.CMS.Tests.Controllers.Lecturas.LecturasDePrueba;

namespace Synergos.CMS.Tests.Controllers.Lecturas;

/// <summary>
/// La correspondencia del expediente de Gobierno en la bandeja genérica (D-VERT-3.1b), con DOS ciudadanos sobre la
/// mensajería real y la siembra de la carpeta: cada uno lee la de su expediente y sólo esa, la entidad sale como
/// «Entidad» y un hilo con el contexto de un expediente que no abrió la entidad no es correspondencia del expediente.
/// </summary>
public sealed class LecturaDeMensajesDeGobiernoContractTests : IDisposable
{
    private const string CorreoDeA = "juliana.rios@correo.co";
    private const string CorreoDeB = "andres.torres@correo.co";
    private const string CorreoDeC = "carla@ejemplo.co";

    private readonly StubMessagingService _mensajeria = new();

    private LecturaDeMensajesController Lectura(IMemberAccessGate sesion)
        => new(new IContextoDeMensajes[] { new ContextoDeMensajesDeGobierno() }, _mensajeria, sesion);

    private async Task<JsonElement> HilosDe(IMemberAccessGate sesion)
        => Wire(await Lectura(sesion).Bandeja("gobierno", default)).GetProperty("hilos");

    [Fact]
    public async Task Cada_ciudadano_lee_la_correspondencia_de_su_expediente_y_solo_esa()
    {
        await GovCorrespondenceSeeder.SeedAsync(_mensajeria);

        var deA = await HilosDe(SesionDe(MiClave, CorreoDeA));
        var deB = await HilosDe(SesionDe(OtraClave, CorreoDeB));

        var hilo = Assert.Single(deA.EnumerateArray());
        Assert.Equal("gov:SG-2026-001003", hilo.GetProperty("contexto").GetString());
        Assert.Equal("Radicado SG-2026-001003", hilo.GetProperty("asunto").GetString());
        Assert.Equal(CorrespondenciaDelExpediente.Entidad, hilo.GetProperty("contraparte").GetString());
        var mensajes = hilo.GetProperty("mensajes").EnumerateArray().ToArray();
        Assert.Equal(2, mensajes.Length);
        Assert.Equal(CorrespondenciaDelExpediente.Entidad, mensajes[0].GetProperty("de").GetString());
        Assert.False(mensajes[0].GetProperty("mio").GetBoolean());
        Assert.True(mensajes[1].GetProperty("mio").GetBoolean());

        var deLaOtra = Assert.Single(deB.EnumerateArray());
        Assert.Equal("Radicado SG-2026-001004", deLaOtra.GetProperty("asunto").GetString());
        Assert.Single(deLaOtra.GetProperty("mensajes").EnumerateArray());
    }

    /// <summary>La dirección con que la mensajería guarda a la entidad es de su personal: no sale en la bandeja.</summary>
    [Fact]
    public async Task La_direccion_de_la_entidad_no_sale()
    {
        await GovCorrespondenceSeeder.SeedAsync(_mensajeria);

        var cuerpo = (await HilosDe(SesionDe(MiClave, CorreoDeA))).GetRawText();

        Assert.DoesNotContain(GovCorrespondenceSeeder.OfficerParticipant, cuerpo, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// El contexto lo pone quien abre el hilo: el de otra persona con el contexto del expediente de A no es
    /// correspondencia de la entidad, ni sale firmado por ella.
    /// </summary>
    [Fact]
    public async Task Un_hilo_con_el_contexto_del_expediente_que_no_abrio_la_entidad_no_sale()
    {
        await GovCorrespondenceSeeder.SeedAsync(_mensajeria);
        await _mensajeria.StartThreadAsync("gov:SG-2026-001003", CorreoDeC, CorreoDeA, "Escríbame por aquí.");

        var hilo = Assert.Single((await HilosDe(SesionDe(MiClave, CorreoDeA))).EnumerateArray());

        Assert.Equal(2, hilo.GetProperty("cantidad").GetInt32());
        Assert.DoesNotContain(
            hilo.GetProperty("mensajes").EnumerateArray(),
            m => m.GetProperty("texto").GetString() == "Escríbame por aquí.");
    }

    /// <summary>Los hilos de las otras apps viven en la misma mensajería: aquí no salen.</summary>
    [Fact]
    public async Task Solo_lee_los_hilos_del_expediente()
    {
        await _mensajeria.StartThreadAsync(ContextoDeMensajesDeBlogs.Prefijo, CorreoDeC, CorreoDeA, "Hola.");
        await _mensajeria.StartThreadAsync("tienda:pedido:ord_1", CorreoDeC, CorreoDeA, "Su pedido salió.");

        Assert.Empty((await HilosDe(SesionDe(MiClave, CorreoDeA))).EnumerateArray());
    }

    [Fact]
    public async Task Sin_sesion_es_401()
    {
        Assert.Equal(401, Estado(await Lectura(SinSesion()).Bandeja("gobierno", default)));
    }

    public void Dispose() => _mensajeria.Dispose();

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
