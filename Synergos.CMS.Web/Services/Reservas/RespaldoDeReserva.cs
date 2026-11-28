using System.Globalization;
using System.Net;
using System.Text;
using Synergos.CMS.Interfaces.SynHost;

namespace Synergos.CMS.Web.Services.Reservas;

/// <summary>Los textos del respaldo, del diccionario <c>Booking.Slot</c> (los mismos que pinta la app).</summary>
public sealed record TextosDeLaReserva(
    string Titulo,
    string Servicio,
    string Dia,
    string Hora,
    string Duracion,
    string Minutos,
    string IniciarSesion,
    string NoDisponible,
    string Alternativa,
    string NoConfigurado);

/// <summary>
/// El respaldo SSR de <c>&lt;synergos-reserva&gt;</c> (011-booking-reserva, D-011-R1): la pantalla con la que la app abre, para
/// quien todavía no inició sesión, con el mismo marco y las mismas medidas (<c>syn-ssr-reserva</c> en
/// <c>syn-ssr-fallback.css</c>, espejo de <c>reserva.scss</c>). Así el bloque no mide 0 hasta montar ni empuja lo de abajo.
/// </summary>
/// <remarks>
/// <para><b>No inventa nada que diga la agenda</b>: ni días ni horas ni precio, sólo los controles vacíos. Lo libre lo dice la
/// agenda cuando la app monta; sin la puerta, el respaldo dice que no está disponible y ofrece el enlace alternativo, igual
/// que la app (degradar por ausencia).</para>
///
/// <para>Va <c>inert</c>: hasta que la app monta no se puede elegir nada, y lo elegido se perdería al hidratar. La app vacía el
/// anfitrión al montar y pinta en el mismo sitio (como <c>ehr</c>), así que no lleva la regla <c>:defined</c>.</para>
/// </remarks>
public static class RespaldoDeReserva
{
    private const string Marca = " data-syn-ssr-fallback=\"true\"";

    /// <summary>El respaldo de las props que resolvió el CMS.</summary>
    public static string Html(ReservaProps props, TextosDeLaReserva textos)
    {
        ArgumentNullException.ThrowIfNull(props);
        ArgumentNullException.ThrowIfNull(textos);

        var sb = new StringBuilder();
        sb.Append("<div class=\"syn-ssr-fallback syn-ssr-reserva\"").Append(Marca).Append(" inert>");
        sb.Append("<header class=\"syn-ssr-reserva__head\"><h2 class=\"syn-ssr-reserva__titulo\">")
          .Append(Esc(Limpio(props.Heading) ?? textos.Titulo)).Append("</h2>");
        if (Limpio(props.Subheading) is { } lead)
            sb.Append("<p class=\"syn-ssr-reserva__lead\">").Append(Esc(lead)).Append("</p>");
        sb.Append("</header>");

        var enlace = Limpio(props.EnlaceAlternativo);
        var servicios = props.Servicios ?? [];
        switch (props.Camino)
        {
            case "apagada":
                if (enlace is null) Nota(sb, textos.NoDisponible);
                else Enlace(sb, enlace, textos.Alternativa);
                break;
            case "puerta" when props.Servicio is not null || servicios.Count > 0:
                Elegir(sb, props.Servicio, servicios.Count > 0, textos);
                break;
            case "puerta":
                Nota(sb, textos.NoConfigurado);
                break;
            default:
                Nota(sb, textos.NoDisponible);
                if (enlace is not null) Enlace(sb, enlace, textos.Alternativa);
                break;
        }

        sb.Append("</div>");
        return sb.ToString();
    }

    private static void Elegir(StringBuilder sb, ServicioReservable? servicio, bool variosServicios, TextosDeLaReserva textos)
    {
        sb.Append("<div class=\"syn-ssr-reserva__form\">");
        if (servicio is null && variosServicios)
        {
            Elige(sb, textos.Servicio);
        }
        else if (servicio is not null)
        {
            sb.Append("<p class=\"syn-ssr-reserva__servicio\">").Append(Esc(servicio.Nombre)).Append("</p>")
              .Append("<p class=\"syn-ssr-reserva__meta\">").Append(Esc(textos.Duracion)).Append(": ")
              .Append(servicio.DuracionMinutos.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(Esc(textos.Minutos)).Append("</p>");
        }

        // Sin servicio elegido, la app deja el día deshabilitado hasta que se elija uno: el respaldo, igual.
        sb.Append("<div class=\"syn-ssr-reserva__campos\">");
        Campo(sb, textos.Dia, habilitado: servicio is not null);
        Campo(sb, textos.Hora, habilitado: false);
        sb.Append("</div>");
        Enlace(sb, "/account/login", textos.IniciarSesion);
        sb.Append("</div>");
    }

    private static void Campo(StringBuilder sb, string rotulo, bool habilitado)
        => sb.Append("<label class=\"syn-ssr-reserva__campo\"><span>").Append(Esc(rotulo)).Append("</span>")
             .Append("<select class=\"syn-ssr-reserva__select\"").Append(habilitado ? string.Empty : " disabled")
             .Append("><option value=\"\" selected>—</option></select></label>");

    /// <summary>El servicio en «Reservar»: en la app es el átomo <c>syn-select</c>, y el respaldo copia su forma y su medida.</summary>
    private static void Elige(StringBuilder sb, string rotulo)
        => sb.Append("<label class=\"syn-ssr-reserva__elige\"><span class=\"syn-ssr-reserva__elige-rotulo\">").Append(Esc(rotulo)).Append("</span>")
             .Append("<select class=\"syn-ssr-reserva__elige-campo\"><option value=\"\" selected>—</option></select></label>");

    private static void Nota(StringBuilder sb, string texto)
        => sb.Append("<p class=\"syn-ssr-reserva__nota\">").Append(Esc(texto)).Append("</p>");

    private static void Enlace(StringBuilder sb, string href, string texto)
        => sb.Append("<a class=\"syn-ssr-reserva__cta\" href=\"").Append(Esc(href)).Append("\">").Append(Esc(texto)).Append("</a>");

    private static string? Limpio(string? texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();

    private static string Esc(string texto) => WebUtility.HtmlEncode(texto);
}
