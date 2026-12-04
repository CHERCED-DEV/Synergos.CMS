using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Web.Controllers;

/// <summary>
/// La agenda del día de Booking, del lado del CMS (011-booking-reserva, D-011-R3): el nombre visible de quien reservó, para el
/// personal. Las reservas las lee la puerta (<c>reservas.agenda/detalle</c>); el orquestador sólo sabe la clave del cliente, y
/// su nombre vive aquí.
/// </summary>
/// <remarks>
/// <para><b>Sólo el personal, con los mismos roles que la lectura de la agenda en la puerta</b>
/// (<c>Synergos:Puerta:Flujos:reservas.agenda:Roles</c>): sin sesión 401, sin el rol 403, y sin roles declarados, cerrado.</para>
/// <para><b>Sólo el nombre</b>: ni el correo ni el teléfono. Una clave que no existe no aparece.</para>
/// </remarks>
[ApiController]
[Route("api/reservas/agenda")]
public sealed class AgendaDeReservasController : ControllerBase
{
    /// <summary>Cuántas claves se resuelven de una vez: una agenda del día con más filas que esto no se lee de un vistazo.</summary>
    public const int TopeDeClaves = 200;

    private readonly IMemberAccessGate _sesion;
    private readonly INombresDeMiembros _nombres;
    private readonly IOptionsMonitor<PuertaSettings> _puerta;

    public AgendaDeReservasController(IMemberAccessGate sesion, INombresDeMiembros nombres, IOptionsMonitor<PuertaSettings> puerta)
    {
        _sesion = sesion;
        _nombres = nombres;
        _puerta = puerta;
    }

    /// <summary><c>GET api/reservas/agenda/nombres?claves=a,b</c>: el nombre visible de cada clave (32 hexadecimales).</summary>
    [HttpGet("nombres")]
    public IActionResult Nombres([FromQuery] string? claves)
    {
        if (!_sesion.IsAuthenticated) return StatusCode(StatusCodes.Status401Unauthorized);
        var roles = _puerta.CurrentValue.Flujos.GetValueOrDefault(RealtimeController.FlujoDeLaAgenda)?.Roles
            .Where(r => !string.IsNullOrWhiteSpace(r)).ToList() ?? [];
        if (roles.Count == 0 || !_sesion.HasAnyRole(string.Join(',', roles))) return StatusCode(StatusCodes.Status403Forbidden);

        var pedidas = (claves ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => Guid.TryParseExact(c, "n", out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty)
            .Distinct()
            .Take(TopeDeClaves)
            .ToList();
        var nombres = _nombres.De(pedidas);
        return Ok(new { nombres = nombres.ToDictionary(n => n.Key.ToString("n"), n => n.Value) });
    }
}
