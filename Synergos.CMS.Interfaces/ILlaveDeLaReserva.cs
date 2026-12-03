namespace Synergos.CMS.Interfaces;

/// <summary>
/// La llave del enlace de «Mi reserva» (006-viajes-hoteles, D-006-H2, P-H2-1 = A): el id de una reserva de hotel,
/// firmado. Quien reserva por la directa no tiene cuenta; la llave que le llega en el correo es lo único que le deja
/// ver su reserva y cancelarla.
/// </summary>
/// <remarks>
/// <para><b>El id solo no abre nada.</b> Antes, leer y cancelar una reserva pedían su id, que el asistente enseña en
/// pantalla: quien lo viera podía cancelar la reserva ajena y mover su reembolso. La llave lleva el id dentro, así que
/// un solo parámetro basta (como el aviso de la puerta, G-15), y lo que decide es el id que SALE de la llave, nunca uno
/// que mande el llamador.</para>
/// <para>Mismo patrón que <see cref="ITicketSigner"/>: HMAC-SHA256, hex minúscula, comparación en tiempo constante, y
/// <c>null</c> en vez de excepción para una llave que no cuadra, que es un caso esperado (un enlace mal copiado).</para>
/// </remarks>
public interface ILlaveDeLaReserva
{
    /// <summary>La llave del enlace de la reserva <paramref name="reservationId"/>.</summary>
    string Firmar(string reservationId);

    /// <summary>El id de la reserva que firma <paramref name="llave"/>, o <c>null</c> si no es una llave de este host.</summary>
    string? Abrir(string? llave);
}
