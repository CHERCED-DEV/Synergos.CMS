using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.SynHost;
using Synergos.CMS.Tests.Services.SynHost;
using Synergos.CMS.Web.Services.Reservas;
using Synergos.CMS.Web.Services.SynHost;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// La agenda del día del personal en el CMS (011-booking-reserva, D-011-R3): <see cref="AgendaResolutor"/> decide quién mira
/// con la sesión y los roles de <c>reservas.agenda</c> en la puerta, y el respaldo SSR no pinta nada de la agenda a quien no
/// es del personal. La página es pública: la guarda vive aquí, en la lectura y en el canal.
/// </summary>
public sealed class AgendaDelCmsTests
{
    private readonly IMemberAccessGate _sesion = Substitute.For<IMemberAccessGate>();

    private static IOptionsMonitor<PuertaSettings> Roles(params string[] roles)
    {
        var opciones = Substitute.For<IOptionsMonitor<PuertaSettings>>();
        var ajustes = new PuertaSettings();
        ajustes.Flujos["reservas.agenda"] = new FlujoDeLaPuertaSettings { Acceso = "Personal", Roles = [.. roles] };
        opciones.CurrentValue.Returns(ajustes);
        return opciones;
    }

    private static INegocioDelSitio<NegocioDeReserva> Camino(string camino)
    {
        var negocio = Substitute.For<INegocioDelSitio<NegocioDeReserva>>();
        negocio.Actual().Returns(new NegocioDeReserva(camino));
        return negocio;
    }

    private static IPuertaDeLosFlujos Puerta(bool abre)
    {
        var puerta = Substitute.For<IPuertaDeLosFlujos>();
        puerta.Abre("reservas.agenda").Returns(abre);
        return puerta;
    }

    private static IFichasReservablesDelSitio SitioConMasaje()
    {
        var masaje = ElementoFalso.Ficha(Guid.Parse("51e3c7f8-96f8-4458-a650-5adec6126174"), "Masaje terapéutico · 60 min",
            ("reservable", true), ("duracionMinutos", 60), ("diasDeAtencion", new[] { "lunes", "viernes" }),
            ("abre", "08:00"), ("cierra", "18:00"), ("plazoCancelacionHoras", 24));
        var sitio = Substitute.For<IFichasReservablesDelSitio>();
        sitio.DeLaPeticion().Returns([masaje]);
        return sitio;
    }

    private ElementoResuelto<AgendaProps> Resolver(
        IOptionsMonitor<PuertaSettings>? roles = null, bool laPuertaAbre = true, string camino = CaminoDeReserva.Puerta,
        string? titulo = "Agenda del día", bool esTituloDeLaPagina = false)
        => new AgendaResolutor(ElementoFalso.Fallback, Camino(camino), Puerta(laPuertaAbre), Options.Create(new ListadosSettings()),
                SitioConMasaje(), _sesion, roles ?? Roles("admin"), NullLogger<AgendaResolutor>.Instance)
            .Resolver(ElementoFalso.Con(("heading", titulo), (TituloDeLaPaginaDelBloque.Alias, esTituloDeLaPagina)));

    /// <summary>El texto del respaldo como lo lee la persona: <c>HtmlEncode</c> escribe las tildes como entidades.</summary>
    private static string Texto(ElementoResuelto<AgendaProps> r) => WebUtility.HtmlDecode(r.RespaldoHtml) ?? string.Empty;

    private void DelPersonal()
    {
        _sesion.IsAuthenticated.Returns(true);
        _sesion.HasAnyRole("admin").Returns(true);
    }

    [Fact]
    public void Sin_sesion_el_respaldo_dice_que_es_del_personal_y_ofrece_iniciar_sesion_sin_nada_de_la_agenda()
    {
        var r = Resolver();

        Assert.Equal(AccesoALaAgenda.SinSesion, r.Props.Acceso);
        Assert.Contains("sólo para el personal", Texto(r), StringComparison.Ordinal);
        Assert.Contains("href=\"/account/login\"", r.RespaldoHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("syn-ssr-agenda__reserva", r.RespaldoHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void Con_sesion_y_sin_el_rol_el_respaldo_lo_dice_sin_enlace_ni_agenda()
    {
        _sesion.IsAuthenticated.Returns(true);
        _sesion.HasAnyRole(Arg.Any<string?>()).Returns(false);

        var r = Resolver();

        Assert.Equal(AccesoALaAgenda.SinRol, r.Props.Acceso);
        Assert.Contains("sólo para el personal", Texto(r), StringComparison.Ordinal);
        Assert.DoesNotContain("/account/login", r.RespaldoHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("syn-ssr-agenda__reserva", r.RespaldoHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void El_personal_con_la_puerta_recibe_los_servicios_del_sitio_y_la_reserva_de_alto()
    {
        DelPersonal();

        var r = Resolver();

        Assert.Equal(AccesoALaAgenda.Personal, r.Props.Acceso);
        Assert.Equal(CaminoDeReserva.Puerta, r.Props.Camino);
        Assert.Equal(["Masaje terapéutico · 60 min"], r.Props.Servicios!.Select(s => s.Nombre));
        Assert.Contains("syn-ssr-agenda__reserva", r.RespaldoHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("sólo para el personal", Texto(r), StringComparison.Ordinal);
    }

    [Fact]
    public void El_personal_sin_la_puerta_ve_que_no_esta_disponible()
    {
        DelPersonal();

        var r = Resolver(laPuertaAbre: false);

        Assert.Equal(CaminoDeReserva.NoDisponible, r.Props.Camino);
        Assert.Contains("no está disponible", Texto(r), StringComparison.Ordinal);
        Assert.DoesNotContain("syn-ssr-agenda__reserva", r.RespaldoHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void Sin_roles_declarados_en_la_puerta_nadie_es_del_personal()
    {
        _sesion.IsAuthenticated.Returns(true);
        _sesion.HasAnyRole(Arg.Any<string?>()).Returns(true);

        Assert.Equal(AccesoALaAgenda.SinRol, Resolver(roles: Roles()).Props.Acceso);
    }

    [Fact]
    public void Marcada_como_el_titulo_de_la_pagina_la_agenda_titula_en_h1_tambien_sin_sesion()
    {
        var r = Resolver(esTituloDeLaPagina: true);

        Assert.Equal(1, r.Props.HeadingLevel);
        Assert.Contains("<h1 class=\"syn-ssr-agenda__titulo\">Agenda del d", r.RespaldoHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("<h2", r.RespaldoHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void Sin_marcar_la_agenda_titula_en_h2_y_no_viaja_el_nivel()
    {
        var r = Resolver();

        Assert.Null(r.Props.HeadingLevel);
        Assert.Contains("<h2 class=\"syn-ssr-agenda__titulo\">", r.RespaldoHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("<h1", r.RespaldoHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void El_respaldo_escapa_lo_que_escribio_el_editor()
    {
        var r = Resolver(titulo: "<script>alert(1)</script>");

        Assert.DoesNotContain("<script>", r.RespaldoHtml, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", r.RespaldoHtml, StringComparison.Ordinal);
    }
}
