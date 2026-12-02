using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.SynHost;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services.Reservas;
using Umbraco.Cms.Core.Dictionary;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Web;

namespace Synergos.CMS.Web.Services.SynHost;

/// <summary>
/// <see cref="AgendaProps"/> del bloque <c>elementSynAgenda</c> (011-booking-reserva, D-011-R3): la agenda del día del personal.
/// </summary>
/// <remarks>
/// <para><b>La guarda del SSR</b>: <c>Acceso</c> sale de la sesión y de los roles que la puerta da a <c>reservas.agenda</c>
/// (los mismos que abren su lectura y su canal). Sin el rol, el respaldo dice que es sólo para el personal y el elemento no
/// pide nada; con él, el elemento lee la agenda por la puerta, que vuelve a pedir el rol.</para>
/// <para><b>El camino</b> es el de la reserva (<see cref="CaminoDeReserva.Decidir"/>) sobre el flujo de la agenda: sin la
/// puerta, «no disponible».</para>
/// </remarks>
public sealed class AgendaResolutor : IResolutorSynHost<AgendaProps>
{
    private readonly IPublishedValueFallback _fallback;
    private readonly INegocioDelSitio<NegocioDeReserva> _negocio;
    private readonly IPuertaDeLosFlujos _puerta;
    private readonly IOptions<ListadosSettings> _listados;
    private readonly IUmbracoContextAccessor _contexto;
    private readonly IFichasReservablesDelSitio _fichas;
    private readonly IMemberAccessGate _sesion;
    private readonly IOptionsMonitor<PuertaSettings> _ajustesDeLaPuerta;
    private readonly ILogger<AgendaResolutor> _log;
    private readonly ICultureDictionaryFactory? _diccionarios;

    public AgendaResolutor(
        IPublishedValueFallback fallback, INegocioDelSitio<NegocioDeReserva> negocio, IPuertaDeLosFlujos puerta,
        IOptions<ListadosSettings> listados, IUmbracoContextAccessor contexto, IFichasReservablesDelSitio fichas,
        IMemberAccessGate sesion, IOptionsMonitor<PuertaSettings> ajustesDeLaPuerta, ILogger<AgendaResolutor> log,
        ICultureDictionaryFactory? diccionarios = null)
    {
        _fallback = fallback;
        _negocio = negocio;
        _puerta = puerta;
        _listados = listados;
        _contexto = contexto;
        _fichas = fichas;
        _sesion = sesion;
        _ajustesDeLaPuerta = ajustesDeLaPuerta;
        _log = log;
        _diccionarios = diccionarios;
    }

    public ElementoResuelto<AgendaProps> Resolver(IPublishedElement elemento)
    {
        var editor = new LectorDelEditor(elemento, _fallback, _log);
        var pagina = _contexto.TryGetUmbracoContext(out var contexto) ? contexto.PublishedRequest?.PublishedContent : null;
        var servicios = pagina is null
            ? []
            : _fichas.De(pagina).Select(f => ServiciosReservables.De(f, _fallback, _log)).OfType<ServicioReservable>().ToList();

        var props = new AgendaProps(
            Heading: editor.Texto("heading"),
            Subheading: editor.Texto("subheading"),
            Servicios: servicios.Count > 0 ? servicios : null,
            Camino: CaminoDeReserva.Decidir(_negocio.Actual().Camino, _puerta.Abre(RealtimeController.FlujoDeLaAgenda)),
            Zona: _listados.Value.ZonaHoraria,
            Acceso: Acceso());
        return new ElementoResuelto<AgendaProps>(props, RespaldoHtml: RespaldoDeLaAgenda.Html(props, Textos()));
    }

    /// <summary>Quién mira: sin sesión, sin el rol de la agenda en la puerta, o del personal. Sin roles declarados, nadie lo es.</summary>
    private string Acceso()
    {
        if (!_sesion.IsAuthenticated) return AccesoALaAgenda.SinSesion;
        var roles = _ajustesDeLaPuerta.CurrentValue.Flujos.GetValueOrDefault(RealtimeController.FlujoDeLaAgenda)?.Roles
            .Where(r => !string.IsNullOrWhiteSpace(r)).ToList() ?? [];
        return roles.Count > 0 && _sesion.HasAnyRole(string.Join(',', roles)) ? AccesoALaAgenda.Personal : AccesoALaAgenda.SinRol;
    }

    private TextosDeLaAgenda Textos()
    {
        var diccionario = _diccionarios?.CreateDictionary(CultureInfo.CurrentUICulture);
        string Rotulo(string clave, string respaldo)
            => diccionario?[clave] is { Length: > 0 } texto && texto != clave ? texto : respaldo;
        return new TextosDeLaAgenda(
            Titulo: Rotulo("Booking.Agenda.Defaults.Heading", "Agenda del día"),
            SoloPersonal: Rotulo("Booking.Agenda.OnlyStaff", "Esta agenda es sólo para el personal del negocio."),
            IniciarSesion: Rotulo("Booking.Agenda.SignIn", "Inicia sesión"),
            Cargando: Rotulo("Booking.Agenda.Loading", "Cargando la agenda del día…"),
            NoDisponible: Rotulo("Booking.Agenda.Unavailable", "La agenda no está disponible ahora."));
    }
}

/// <summary>Los textos del respaldo, del diccionario <c>Booking.Agenda</c> (los mismos que pinta la app).</summary>
public sealed record TextosDeLaAgenda(string Titulo, string SoloPersonal, string IniciarSesion, string Cargando, string NoDisponible);

/// <summary>
/// El respaldo SSR de <c>&lt;synergos-agenda&gt;</c>: lo que la app pinta antes de leer, con la guarda del personal. Sin el rol
/// no hay nada de la agenda en el HTML; con él, sólo la reserva de alto mientras la app lee.
/// </summary>
public static class RespaldoDeLaAgenda
{
    public static string Html(AgendaProps props, TextosDeLaAgenda textos)
    {
        ArgumentNullException.ThrowIfNull(props);
        ArgumentNullException.ThrowIfNull(textos);

        var sb = new StringBuilder();
        sb.Append("<div class=\"syn-ssr-fallback syn-ssr-agenda\" data-syn-ssr-fallback=\"true\" inert>");
        sb.Append("<header class=\"syn-ssr-agenda__head\"><h2 class=\"syn-ssr-agenda__titulo\">")
          .Append(Esc(Limpio(props.Heading) ?? textos.Titulo)).Append("</h2>");
        if (Limpio(props.Subheading) is { } lead) sb.Append("<p class=\"syn-ssr-agenda__lead\">").Append(Esc(lead)).Append("</p>");
        sb.Append("</header>");

        switch (props.Acceso)
        {
            case AccesoALaAgenda.Personal when props.Camino == CaminoDeReserva.Puerta:
                sb.Append("<p class=\"syn-ssr-agenda__nota\">").Append(Esc(textos.Cargando)).Append("</p>")
                  .Append("<div class=\"syn-ssr-agenda__reserva\"></div>");
                break;
            case AccesoALaAgenda.Personal:
                sb.Append("<p class=\"syn-ssr-agenda__nota\">").Append(Esc(textos.NoDisponible)).Append("</p>");
                break;
            case AccesoALaAgenda.SinSesion:
                sb.Append("<p class=\"syn-ssr-agenda__nota\">").Append(Esc(textos.SoloPersonal)).Append("</p>")
                  .Append("<a class=\"syn-ssr-agenda__cta\" href=\"/account/login\">").Append(Esc(textos.IniciarSesion)).Append("</a>");
                break;
            default:
                sb.Append("<p class=\"syn-ssr-agenda__nota\">").Append(Esc(textos.SoloPersonal)).Append("</p>");
                break;
        }

        sb.Append("</div>");
        return sb.ToString();
    }

    private static string? Limpio(string? texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();

    private static string Esc(string texto) => WebUtility.HtmlEncode(texto);
}
