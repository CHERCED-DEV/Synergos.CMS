namespace Synergos.CMS.Interfaces;

/// <summary>
/// El nombre visible de unos miembros, por su clave (011-booking-reserva, D-011-R3): lo que la agenda del día le muestra al
/// personal. Sólo el nombre: ni el correo ni el teléfono salen de aquí.
/// </summary>
public interface INombresDeMiembros
{
    /// <summary>El nombre de cada clave que existe y lo tiene; las demás no aparecen.</summary>
    IReadOnlyDictionary<Guid, string> De(IEnumerable<Guid> claves);
}
