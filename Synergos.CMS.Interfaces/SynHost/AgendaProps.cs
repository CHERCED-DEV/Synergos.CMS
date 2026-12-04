namespace Synergos.CMS.Interfaces.SynHost;

/// <summary>
/// Lo que viaja a <c>&lt;synergos-agenda&gt;</c>, la agenda del día de las reservas para el personal del negocio
/// (011-booking-reserva, D-011-R3).
/// </summary>
/// <remarks>
/// <para><b>Es una FUNCIONALIDAD</b> (ADR 0134): del editor, el título y el subtítulo (y si es el título de la página); del
/// sitio, sus servicios reservables, el camino (el de la reserva, ADR 0137) y la zona; y de la petición, si quien mira es del
/// personal.</para>
///
/// <para><b>La guarda vive en el código, no en la página</b>: la página es pública, y <c>Acceso</c> dice qué ve quien entra.
/// La lectura de la agenda y el canal en vivo vuelven a pedir el rol en el servidor.</para>
///
/// <para><b>Sus textos</b> son la sección <c>Booking.Agenda</c> del diccionario (ADR 0136).</para>
/// </remarks>
[ElementoSynHost("agenda", TipoDeColocable.Funcionalidad, Diccionario = ["Booking.Agenda"])]
public sealed record AgendaProps(
    [property: CampoSynHost(OrigenDelCampo.Contenido)] string? Heading,
    [property: CampoSynHost(OrigenDelCampo.Contenido)] string? Subheading,
    [property: CampoSynHost(OrigenDelCampo.Contenido)] IReadOnlyList<ServicioReservable>? Servicios,
    [property: CampoSynHost(OrigenDelCampo.Negocio)] string Camino,
    [property: CampoSynHost(OrigenDelCampo.Negocio)] string Zona,
    [property: CampoSynHost(OrigenDelCampo.Sesion)] string Acceso,
    // El nivel del título (D-016-Y4): 1 cuando el editor marcó «Es el título de la página»; sin él, la pieza usa el 2.
    [property: CampoSynHost(OrigenDelCampo.Decision)] int? HeadingLevel = null);

/// <summary>Qué ve quien entra a la agenda: es del personal, no inició sesión, o la inició sin el rol.</summary>
public static class AccesoALaAgenda
{
    public const string Personal = "personal";
    public const string SinSesion = "sin-sesion";
    public const string SinRol = "sin-rol";
}
