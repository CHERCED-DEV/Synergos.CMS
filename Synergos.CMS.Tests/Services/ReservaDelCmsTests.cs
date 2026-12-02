using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.SynHost;
using Synergos.CMS.Tests.Services.SynHost;
using Synergos.CMS.Web.Services.Puerta;
using Synergos.CMS.Web.Services.Reservas;
using Synergos.CMS.Web.Services.SynHost;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Web;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// Lo del CMS en la reserva de un servicio (011-booking-reserva): la sección de negocio con su camino
/// (<c>puerta</c>/<c>apagada</c>), el resolver del elemento —que lee el servicio de la ficha reservable que eligió el
/// editor— y la entrada de la puerta con el enlace del aviso.
/// </summary>
public sealed class ReservaDelCmsTests
{
    private static readonly Guid Masaje = Guid.Parse("51e3c7f8-96f8-4458-a650-5adec6126174");
    private static readonly Guid Bogota = Guid.Parse("8b0e2f6a-1c3d-4e5f-9a7b-6c5d4e3f2a10");

    // ── La sección (T011) ────────────────────────────────────────────────────────────────────

    [Fact]
    public void Sin_declarar_nada_el_sitio_reserva_por_la_puerta()
        => Assert.Equal(new NegocioDeReserva(CaminoDeReserva.Puerta), new ReservaFeatureSettings().Para(null));

    [Fact]
    public void Un_sitio_apaga_la_reserva_y_los_demas_la_conservan()
    {
        var seccion = Seccion(new() { [$"Sitios:{Bogota}:Camino"] = " Apagada " });

        Assert.Equal(CaminoDeReserva.Apagada, seccion.Para(Bogota).Camino);
        Assert.Equal(CaminoDeReserva.Puerta, seccion.Para(Guid.NewGuid()).Camino);
        Assert.Empty(seccion.Problemas());
    }

    [Theory]
    [InlineData("directa")]
    [InlineData("puertas")]
    public void Una_palabra_que_no_es_ninguna_de_las_dos_no_deja_arrancar(string mala)
    {
        var problema = Assert.Single(Seccion(new() { ["Camino"] = mala }).Problemas());
        Assert.Contains(mala, problema, StringComparison.Ordinal);
    }

    // ── El camino que llega al elemento (T012, T034) ─────────────────────────────────────────

    [Theory]
    [InlineData(CaminoDeReserva.Puerta, true, CaminoDeReserva.Puerta)]
    [InlineData(CaminoDeReserva.Puerta, false, CaminoDeReserva.NoDisponible)]
    [InlineData(CaminoDeReserva.Apagada, true, CaminoDeReserva.Apagada)]
    [InlineData(CaminoDeReserva.Apagada, false, CaminoDeReserva.Apagada)]
    public void Lo_declarado_gana_y_sin_puerta_no_hay_reserva(string declarado, bool laPuertaAbre, string llega)
        => Assert.Equal(llega, Resolver(Declarado(declarado), Puerta(laPuertaAbre), Bloque()).Camino);

    // ── El servicio sale de la ficha (T012) ──────────────────────────────────────────────────

    [Fact]
    public void El_servicio_viaja_con_la_clave_de_su_ficha_y_lo_que_ella_declara()
    {
        var props = Resolver(Declarado(CaminoDeReserva.Puerta), Puerta(true), Bloque());

        Assert.Equal("Reserva tu cita", props.Heading);
        Assert.Equal("/booking/contacto/", props.EnlaceAlternativo);
        Assert.Equal("America/Bogota", props.Zona);
        var servicio = Assert.IsType<ServicioReservable>(props.Servicio);
        Assert.Equal(Masaje.ToString("D"), servicio.Id);
        Assert.Equal("Masaje terapéutico · 60 min", servicio.Nombre);
        Assert.Equal(60, servicio.DuracionMinutos);
        Assert.Equal(["Monday", "Wednesday", "Saturday"], servicio.Dias);
        Assert.Equal(("08:00", "18:00"), (servicio.Abre, servicio.Cierra));
    }

    [Fact]
    public void Una_ficha_no_marcada_reservable_no_viaja_como_servicio()
        => Assert.Null(Resolver(Declarado(CaminoDeReserva.Puerta), Puerta(true), Bloque(reservable: false)).Servicio);

    [Theory]
    [InlineData(0, "08:00", "18:00")]
    [InlineData(60, "8", "18:00")]
    [InlineData(60, "18:00", "08:00")]
    public void Una_ficha_reservable_incompleta_no_ofrece_horas(int duracion, string abre, string cierra)
        => Assert.Null(Resolver(Declarado(CaminoDeReserva.Puerta), Puerta(true), Bloque(duracion: duracion, abre: abre, cierra: cierra)).Servicio);

    [Fact]
    public void Sin_ficha_elegida_y_fuera_de_una_ficha_reservable_no_hay_servicio()
    {
        Assert.Null(Resolver(Declarado(CaminoDeReserva.Puerta), Puerta(true), ElementoFalso.Con(("heading", "Reserva tu cita"))).Servicio);
        var pagina = ElementoFalso.Ficha(Guid.NewGuid(), "Reservar");
        Assert.Null(Resolver(Declarado(CaminoDeReserva.Puerta), Puerta(true), ElementoFalso.Con(("heading", "Reserva tu cita")), pagina).Servicio);
    }

    [Fact]
    public void Sin_ficha_elegida_vale_la_ficha_reservable_que_contiene_el_bloque()
    {
        var ficha = ElementoFalso.Ficha(Masaje, "Masaje terapéutico · 60 min",
            ("reservable", true), ("duracionMinutos", 60), ("diasDeAtencion", new[] { "lunes" }), ("abre", "08:00"), ("cierra", "18:00"));

        var servicio = Resolver(Declarado(CaminoDeReserva.Puerta), Puerta(true), ElementoFalso.Con(("heading", "Reserva tu cita")), ficha).Servicio;

        Assert.Equal(Masaje.ToString("D"), Assert.IsType<ServicioReservable>(servicio).Id);
    }

    // ── Fuera de una ficha: los servicios del sitio (D-011-R1) ───────────────────────────────

    [Fact]
    public void Fuera_de_una_ficha_y_sin_elegir_viajan_los_servicios_reservables_y_completos_del_sitio()
    {
        var masaje = FichaReservable(Masaje, "Masaje terapéutico · 60 min");
        var asesoria = FichaReservable(Guid.NewGuid(), "Asesoría express · 30 min", duracion: 30);
        var incompleta = FichaReservable(Guid.NewGuid(), "Sala de reuniones · 2 h", duracion: 0);
        var sinMarcar = FichaReservable(Guid.NewGuid(), "Auditorio · jornada", reservable: false);

        var props = Resolver(Declarado(CaminoDeReserva.Puerta), Puerta(true), ElementoFalso.Con(("heading", "Reserva tu cita")),
            Pagina("Reservar"), Sitio(masaje, incompleta, asesoria, sinMarcar));

        Assert.Null(props.Servicio);
        Assert.Equal([("Masaje terapéutico · 60 min", 60), ("Asesoría express · 30 min", 30)],
            props.Servicios!.Select(s => (s.Nombre, s.DuracionMinutos)));
    }

    /// <summary>D-011-R2: cada servicio viaja con el plazo de SU ficha, el mismo número con que la agenda deja cancelar.</summary>
    [Fact]
    public void Cada_servicio_lleva_el_plazo_para_cancelar_de_su_ficha_y_nunca_negativo()
    {
        var props = Resolver(Declarado(CaminoDeReserva.Puerta), Puerta(true), ElementoFalso.Con(("heading", "Reserva tu cita")),
            Pagina("Reservar"), Sitio(FichaReservable(Masaje, "Masaje terapéutico · 60 min", plazo: 24),
                FichaReservable(Guid.NewGuid(), "Auditorio · jornada", plazo: 72), FichaReservable(Guid.NewGuid(), "Sala · 2 h", plazo: -5)));

        Assert.Equal([24, 72, 0], props.Servicios!.Select(s => s.PlazoCancelacionHoras));
    }

    [Fact]
    public void En_una_ficha_o_con_una_ficha_elegida_se_ofrece_esa_sola_y_no_las_del_sitio()
    {
        var sitio = Sitio(FichaReservable(Guid.NewGuid(), "Asesoría express · 30 min", duracion: 30));
        var enLaFicha = FichaReservable(Masaje, "Masaje terapéutico · 60 min");
        var fichaSinMarcar = FichaReservable(Guid.NewGuid(), "Auditorio · jornada", reservable: false);
        var bloque = ElementoFalso.Con(("heading", "Reserva tu cita"));

        foreach (var props in new[]
        {
            Resolver(Declarado(CaminoDeReserva.Puerta), Puerta(true), bloque, enLaFicha, sitio),
            Resolver(Declarado(CaminoDeReserva.Puerta), Puerta(true), Bloque(), Pagina("Reservar"), sitio),
        })
        {
            Assert.Equal(Masaje.ToString("D"), props.Servicio?.Id);
            Assert.Equal([Masaje.ToString("D")], props.Servicios!.Select(s => s.Id));
        }
        var sinMarcar = Resolver(Declarado(CaminoDeReserva.Puerta), Puerta(true), bloque, fichaSinMarcar, sitio);
        Assert.Null(sinMarcar.Servicio);
        Assert.Null(sinMarcar.Servicios);
    }

    [Fact]
    public void Un_sitio_sin_servicios_reservables_no_manda_una_lista_vacia()
        => Assert.Null(Resolver(Declarado(CaminoDeReserva.Puerta), Puerta(true), ElementoFalso.Con(("heading", "Reserva tu cita")),
            Pagina("Reservar"), Sitio(FichaReservable(Guid.NewGuid(), "Auditorio · jornada", reservable: false))).Servicios);

    // ── El respaldo SSR (D-011-R1): la pantalla con la que abre la app, sin inventar la agenda ──

    [Fact]
    public void El_respaldo_de_una_ficha_es_la_pantalla_de_elegir_sin_dias_ni_horas_ni_precio()
    {
        var html = Respaldo(Declarado(CaminoDeReserva.Puerta), Puerta(true), Bloque());

        Assert.Contains("data-syn-ssr-fallback=\"true\"", html, StringComparison.Ordinal);
        Assert.Contains(" inert>", html, StringComparison.Ordinal);
        Assert.Contains("<h2 class=\"syn-ssr-reserva__titulo\">Reserva tu cita</h2>", html, StringComparison.Ordinal);
        Assert.Contains("Masaje terapéutico · 60 min".Replace("é", "&#233;").Replace("·", "&#183;"), html, StringComparison.Ordinal);
        Assert.Contains("Duraci&#243;n: 60 min", html, StringComparison.Ordinal);
        Assert.Contains("Inicia sesi&#243;n para reservar", html, StringComparison.Ordinal);
        Assert.Equal(2, CuentaDe(html, "<select"));
        Assert.Equal(1, CuentaDe(html, " disabled>"));
        Assert.Equal(2, CuentaDe(html, "<option"));
        Assert.DoesNotMatch(@"\d{2}:\d{2}|\$|COP|libre", html);
    }

    [Fact]
    public void El_respaldo_de_reservar_pide_primero_el_servicio()
    {
        var html = Respaldo(Declarado(CaminoDeReserva.Puerta), Puerta(true), ElementoFalso.Con(("heading", "Reserva tu cita")),
            Pagina("Reservar"), Sitio(FichaReservable(Masaje, "Masaje terapéutico · 60 min")));

        Assert.Contains("<span class=\"syn-ssr-reserva__elige-rotulo\">Servicio</span>", html, StringComparison.Ordinal);
        Assert.Equal(3, CuentaDe(html, "<select"));
        Assert.Equal(2, CuentaDe(html, " disabled>"));
        Assert.DoesNotContain("syn-ssr-reserva__servicio", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CaminoDeReserva.Puerta, false, true, "La reserva en l&#237;nea no est&#225; disponible ahora.", "/synergos/contacto/")]
    [InlineData(CaminoDeReserva.Puerta, false, false, "La reserva en l&#237;nea no est&#225; disponible ahora.", null)]
    [InlineData(CaminoDeReserva.Apagada, true, true, null, "/synergos/contacto/")]
    [InlineData(CaminoDeReserva.Apagada, true, false, "La reserva en l&#237;nea no est&#225; disponible ahora.", null)]
    public void Sin_la_puerta_el_respaldo_lo_dice_con_el_enlace_alternativo_y_sin_horario(
        string declarado, bool laPuertaAbre, bool conEnlace, string? nota, string? enlace)
    {
        var bloque = conEnlace ? Bloque(enlace: "/synergos/contacto/") : Bloque(enlace: null);

        var html = Respaldo(Declarado(declarado), Puerta(laPuertaAbre), bloque);

        Assert.Equal(nota is not null, html.Contains("syn-ssr-reserva__nota", StringComparison.Ordinal));
        if (nota is not null) Assert.Contains(nota, html, StringComparison.Ordinal);
        if (enlace is null) Assert.DoesNotContain("syn-ssr-reserva__cta", html, StringComparison.Ordinal);
        else Assert.Contains($"href=\"{enlace}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<select", html, StringComparison.Ordinal);
    }

    [Fact]
    public void El_respaldo_escapa_lo_que_escribio_el_editor()
    {
        var html = Respaldo(Declarado(CaminoDeReserva.Puerta), Puerta(true), ElementoFalso.Con(("heading", "<script>x</script>")),
            Pagina("Reservar"), Sitio());

        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
    }

    // ── La puerta y el enlace del aviso (T010, T014) ─────────────────────────────────────────

    [Fact]
    public void La_puerta_abre_la_reserva_a_miembros_con_su_clase_de_sujeto_y_el_enlace_que_lee_el_elemento()
    {
        var flujo = AppSettings().GetProperty("Synergos").GetProperty("Puerta").GetProperty("Flujos").GetProperty(CaminoDeReserva.Flujo);

        Assert.Equal("Miembro", flujo.GetProperty("Acceso").GetString());
        Assert.Equal("reservas.cliente", flujo.GetProperty("SujetoKind").GetString());
        var ruta = flujo.GetProperty("Aviso").GetProperty("Ruta").GetString()!;
        Assert.Contains("reserva={id}", ruta.Split('?').Last().Split('&'));
        Assert.NotEmpty(TablaDeLaPuerta.Incrustada().DelFlujo(CaminoDeReserva.Flujo));
    }

    /// <summary>
    /// T030 (NB-3): sin sesión sólo se abre la lectura de las franjas, con su freno; el arranque lo cruza con el
    /// contrato incrustado y rechaza abrir a invitados lo que pone sujeto, llave o contacto.
    /// </summary>
    [Fact]
    public void Sin_sesion_solo_se_abren_las_franjas_y_el_arranque_lo_acepta_contra_el_contrato()
    {
        var flujo = AppSettings().GetProperty("Synergos").GetProperty("Puerta").GetProperty("Flujos").GetProperty(CaminoDeReserva.Flujo);
        var ajustes = JsonSerializer.Deserialize<FlujoDeLaPuertaSettings>(flujo.GetRawText())!;

        Assert.Equal(["disponibilidad"], ajustes.Invitado);
        Assert.Equal(AccesoDeLaPuerta.FrenoPorDefecto, ajustes.FrenoPorMinuto);
        Assert.Contains(TablaDeLaPuerta.Incrustada().DelFlujo(CaminoDeReserva.Flujo), o => o.Operacion == "disponibilidad");
        var arranque = new ValidadorDeLaPuerta(TablaDeLaPuerta.Incrustada(), new Synergos.CMS.Web.Services.SeccionesDelSitio([], new ServiceCollection().BuildServiceProvider()))
            .Validate(null, new PuertaSettings
            {
                Flujos = new Dictionary<string, FlujoDeLaPuertaSettings>(StringComparer.Ordinal) { [CaminoDeReserva.Flujo] = ajustes },
            });
        Assert.True(arranque.Succeeded, arranque.FailureMessage);
    }

    // ── Montaje ──────────────────────────────────────────────────────────────────────────────

    private static ReservaFeatureSettings Seccion(Dictionary<string, string?> claves)
        => new ConfigurationBuilder().AddInMemoryCollection(claves).Build().Get<ReservaFeatureSettings>()!;

    private static INegocioDelSitio<NegocioDeReserva> Declarado(string camino)
    {
        var negocio = Substitute.For<INegocioDelSitio<NegocioDeReserva>>();
        negocio.Actual().Returns(new NegocioDeReserva(camino));
        return negocio;
    }

    private static IPuertaDeLosFlujos Puerta(bool abre)
    {
        var puerta = Substitute.For<IPuertaDeLosFlujos>();
        puerta.Abre(CaminoDeReserva.Flujo).Returns(abre);
        return puerta;
    }

    private static IPublishedElement Bloque(
        bool reservable = true, int duracion = 60, string abre = "08:00", string cierra = "18:00", string? enlace = "/booking/contacto/")
        => ElementoFalso.Con(
            ("heading", "Reserva tu cita"),
            ("servicio", ElementoFalso.Ficha(Masaje, "Masaje terapéutico · 60 min",
                ("reservable", reservable), ("duracionMinutos", duracion),
                ("diasDeAtencion", new[] { "lunes", "miércoles", "sábado", "festivo" }), ("abre", abre), ("cierra", cierra))),
            ("enlaceAlternativo", enlace is null ? null : ElementoFalso.Enlace(enlace, "Escríbenos")));

    /// <summary>Una ficha con la composición «reservable», marcada o no.</summary>
    private static IPublishedContent FichaReservable(Guid key, string nombre, bool reservable = true, int duracion = 60, int plazo = 24)
        => ElementoFalso.Ficha(key, nombre,
            ("reservable", reservable), ("duracionMinutos", duracion), ("diasDeAtencion", new[] { "lunes", "viernes" }),
            ("abre", "08:00"), ("cierra", "18:00"), ("plazoCancelacionHoras", plazo));

    /// <summary>Una página que no es una ficha: no tiene ninguna propiedad de la composición.</summary>
    private static IPublishedContent Pagina(string nombre)
    {
        var pagina = ElementoFalso.Ficha(Guid.NewGuid(), nombre);
        pagina.GetProperty(Arg.Any<string>()).Returns((IPublishedProperty?)null);
        // HasProperty mira el TIPO de la página, no sus valores.
        pagina.ContentType.GetPropertyType(Arg.Any<string>()).Returns((IPublishedPropertyType?)null);
        return pagina;
    }

    private static IFichasReservablesDelSitio Sitio(params IPublishedContent[] fichas)
    {
        var sitio = Substitute.For<IFichasReservablesDelSitio>();
        sitio.De(Arg.Any<IPublishedContent>()).Returns(fichas);
        return sitio;
    }

    private static ReservaProps Resolver(
        INegocioDelSitio<NegocioDeReserva> negocio, IPuertaDeLosFlujos puerta, IPublishedElement bloque, IPublishedContent? pagina = null,
        IFichasReservablesDelSitio? sitio = null)
        => Resolutor(negocio, puerta, pagina, sitio).Resolver(bloque).Props;

    private static string Respaldo(
        INegocioDelSitio<NegocioDeReserva> negocio, IPuertaDeLosFlujos puerta, IPublishedElement bloque, IPublishedContent? pagina = null,
        IFichasReservablesDelSitio? sitio = null)
        => Resolutor(negocio, puerta, pagina, sitio).Resolver(bloque).RespaldoHtml!;

    private static ReservaResolutor Resolutor(
        INegocioDelSitio<NegocioDeReserva> negocio, IPuertaDeLosFlujos puerta, IPublishedContent? pagina, IFichasReservablesDelSitio? sitio)
        => new(ElementoFalso.Fallback, negocio, puerta, Options.Create(new ListadosSettings()), Contexto(pagina), sitio ?? Sitio(),
            NullLogger<ReservaResolutor>.Instance);

    private static int CuentaDe(string texto, string trozo)
        => (texto.Length - texto.Replace(trozo, string.Empty, StringComparison.Ordinal).Length) / trozo.Length;

    /// <summary>El contexto de una petición que pinta <paramref name="pagina"/> (sin página: fuera de una petición).</summary>
    private static IUmbracoContextAccessor Contexto(IPublishedContent? pagina)
    {
        var accesor = Substitute.For<IUmbracoContextAccessor>();
        if (pagina is null) return accesor;
        var peticion = Substitute.For<IPublishedRequest>();
        peticion.PublishedContent.Returns(pagina);
        var contexto = Substitute.For<IUmbracoContext>();
        contexto.PublishedRequest.Returns(peticion);
        accesor.TryGetUmbracoContext(out Arg.Any<IUmbracoContext?>()).Returns(x => { x[0] = contexto; return true; });
        return accesor;
    }

    private static JsonElement AppSettings()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln"))) dir = dir.Parent;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "Synergos.CMS.Web", "appsettings.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return doc.RootElement.Clone();
    }
}
