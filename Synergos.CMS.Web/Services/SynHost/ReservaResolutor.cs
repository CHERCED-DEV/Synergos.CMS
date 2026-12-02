using System.Globalization;
using Microsoft.Extensions.Options;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.SynHost;
using Synergos.CMS.Web.Services.Reservas;
using Umbraco.Cms.Core.Dictionary;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Web;

namespace Synergos.CMS.Web.Services.SynHost;

/// <summary>
/// <c>elementSynReserva</c> → <see cref="ReservaProps"/> (011-booking-reserva): lo que escribe el editor, el servicio
/// reservable que eligió (leído de SU ficha) y el camino del sitio de la petición (ADR 0137).
/// </summary>
/// <remarks>
/// <para><b>El servicio sale de la ficha, no del bloque</b>: el editor elige la ficha —o deja el selector vacío y vale
/// la ficha donde está el bloque— y lo reservable —duración, días, horario— es lo que la ficha declara en su composición
/// «reservable», lo MISMO que el CMS publica como oferta.
/// Una ficha no marcada reservable, o incompleta, no viaja como servicio: el elemento lo dice y no ofrece horas.</para>
///
/// <para><b>El camino lo decide acá el CMS</b> (<see cref="CaminoDeReserva.Decidir"/>): <c>apagada</c> si el sitio lo
/// declara; si no, la puerta cuando abre <see cref="CaminoDeReserva.Flujo"/>; si no, <c>no-disponible</c>.</para>
///
/// <para><b>Lo que el bloque ofrece</b> (D-011-R1) viaja en <c>Servicios</c>: en una ficha, ese servicio solo (y también en
/// <c>Servicio</c>, el de entrada); sin ficha elegida, en una página que no lleva la composición «reservable» —«Reservar»—,
/// los servicios reservables del sitio (<see cref="IFichasReservablesDelSitio"/>), sin <c>Servicio</c>: quien reserva elige
/// uno. Con la misma regla que una ficha sola: sólo los marcados y completos.</para>
///
/// <para><b>El respaldo SSR</b> (<see cref="RespaldoDeReserva"/>) es la pantalla con la que la app abre, para que el bloque no
/// mida 0 hasta montar.</para>
/// </remarks>
public sealed class ReservaResolutor : IResolutorSynHost<ReservaProps>
{
    private readonly IPublishedValueFallback _fallback;
    private readonly INegocioDelSitio<NegocioDeReserva> _negocio;
    private readonly IPuertaDeLosFlujos _puerta;
    private readonly IOptions<ListadosSettings> _listados;
    private readonly IUmbracoContextAccessor _contexto;
    private readonly IFichasReservablesDelSitio _fichas;
    private readonly ILogger<ReservaResolutor> _log;
    private readonly ICultureDictionaryFactory? _diccionarios;

    public ReservaResolutor(
        IPublishedValueFallback fallback, INegocioDelSitio<NegocioDeReserva> negocio, IPuertaDeLosFlujos puerta,
        IOptions<ListadosSettings> listados, IUmbracoContextAccessor contexto, IFichasReservablesDelSitio fichas,
        ILogger<ReservaResolutor> log, ICultureDictionaryFactory? diccionarios = null)
    {
        _fallback = fallback;
        _negocio = negocio;
        _puerta = puerta;
        _listados = listados;
        _contexto = contexto;
        _fichas = fichas;
        _log = log;
        _diccionarios = diccionarios;
    }

    public ElementoResuelto<ReservaProps> Resolver(IPublishedElement elemento)
    {
        var editor = new LectorDelEditor(elemento, _fallback, _log);
        var elegida = elemento.Value<IPublishedContent>(_fallback, "servicio");
        var pagina = PaginaActual();
        var ficha = elegida ?? (pagina is not null && pagina.HasProperty(FichaReservable.Marca) ? pagina : null);
        var servicio = Servicio(ficha);

        var props = new ReservaProps(
            Heading: editor.Texto("heading"),
            Subheading: editor.Texto("subheading"),
            Servicio: servicio,
            Servicios: servicio is not null ? [servicio] : ficha is null && pagina is not null ? DelSitio(pagina) : null,
            EnlaceAlternativo: editor.Enlace("enlaceAlternativo")?.Url,
            Camino: CaminoDeReserva.Decidir(_negocio.Actual().Camino, _puerta.Abre(CaminoDeReserva.Flujo)),
            Zona: _listados.Value.ZonaHoraria);
        return new ElementoResuelto<ReservaProps>(props, RespaldoHtml: RespaldoDeReserva.Html(props, Textos()));
    }

    /// <summary>Los servicios reservables del sitio de <paramref name="pagina"/>, o <c>null</c> si no hay ninguno.</summary>
    private IReadOnlyList<ServicioReservable>? DelSitio(IPublishedContent pagina)
    {
        var servicios = _fichas.De(pagina).Select(Servicio).OfType<ServicioReservable>().ToList();
        return servicios.Count > 0 ? servicios : null;
    }

    /// <summary>Los textos del respaldo (<c>Booking.Slot</c>); sin traducción, los mismos respaldos que la app.</summary>
    private TextosDeLaReserva Textos()
    {
        var diccionario = _diccionarios?.CreateDictionary(CultureInfo.CurrentUICulture);
        string Rotulo(string clave, string respaldo)
            => diccionario?[clave] is { Length: > 0 } texto && texto != clave ? texto : respaldo;
        return new TextosDeLaReserva(
            Titulo: Rotulo("Booking.Slot.Defaults.Heading", "Reserva tu cita"),
            Servicio: Rotulo("Booking.Slot.Service", "Servicio"),
            Dia: Rotulo("Booking.Slot.Day", "Día"),
            Hora: Rotulo("Booking.Slot.Time", "Hora"),
            Duracion: Rotulo("Booking.Slot.Duration", "Duración"),
            Minutos: Rotulo("Booking.Slot.Minutes", "min"),
            IniciarSesion: Rotulo("Booking.Slot.SignIn", "Inicia sesión para reservar"),
            NoDisponible: Rotulo("Booking.Slot.Unavailable", "La reserva en línea no está disponible ahora."),
            Alternativa: Rotulo("Booking.Slot.Alternative", "Escríbenos para reservar"),
            NoConfigurado: Rotulo("Booking.Slot.NotConfigured", "Este bloque todavía no tiene un servicio reservable."));
    }

    /// <summary>La página de la petición: la ficha que contiene el bloque cuando el editor no eligió otra.</summary>
    private IPublishedContent? PaginaActual()
        => _contexto.TryGetUmbracoContext(out var contexto) ? contexto.PublishedRequest?.PublishedContent : null;

    /// <summary>El servicio de la ficha, o <c>null</c> si no está marcada reservable o le falta algo para reservarse.</summary>
    private ServicioReservable? Servicio(IPublishedContent? ficha)
    {
        if (ficha is null || !ficha.Value<bool>(_fallback, FichaReservable.Marca)) return null;

        var duracion = ficha.Value<int>(_fallback, "duracionMinutos");
        var abre = ficha.Value<string>(_fallback, "abre")?.Trim();
        var cierra = ficha.Value<string>(_fallback, "cierra")?.Trim();
        var dias = FichaReservable.DiasDe(ficha.Value<IEnumerable<string>>(_fallback, "diasDeAtencion"))
            .Select(d => d.ToString()).ToList();

        var horario = FichaReservable.Hora(abre) is { } desde && FichaReservable.Hora(cierra) is { } hasta && desde < hasta;
        if (duracion <= 0 || dias.Count == 0 || !horario)
        {
            _log.LogWarning("La ficha {Ficha} está marcada reservable y le falta duración, días u horario: no se ofrece para reservar.", ficha.Key);
            return null;
        }

        return new ServicioReservable(ficha.Key.ToString("D"), ficha.Name ?? string.Empty, duracion, dias, abre!, cierra!,
            Math.Max(0, ficha.Value<int>(_fallback, "plazoCancelacionHoras")));
    }
}
