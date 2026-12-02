using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services;

/// <summary>
/// Los viajes de quien viaja: lo «mío» de Viajes (D-VERT-3.1b). Lo usan «Mis viajes» (<c>TravelController</c>) y la lectura
/// genérica de pedidos; qué viaje es de quién lo decide <see cref="TravelCartService.EsDelViajero"/>.
/// </summary>
/// <remarks>
/// <para><b>Quién viaja es el correo de la sesión</b>: un viaje se reserva a un correo, con sesión o sin ella. Sin sesión
/// no hay viajes que listar.</para>
///
/// <para>El detalle por referencia de la app (<c>api/travel/order/{ref}</c>) sigue siendo una URL-capacidad: tener la
/// referencia es la autorización, para que quien compró sin cuenta vuelva a su reserva. Esto no la toca; es lo que se lee
/// con la sesión, y ahí un viaje de otro correo es ajeno.</para>
/// </remarks>
public sealed class ViajesDelViajero
{
    private readonly ITravelCartService _viajes;

    /// <summary>Sobre el carrito de viaje, que guarda cada viaje con el correo de su checkout.</summary>
    public ViajesDelViajero(ITravelCartService viajes)
        => _viajes = viajes ?? throw new ArgumentNullException(nameof(viajes));

    /// <summary>El correo de quien viaja, o nulo sin sesión o sin correo.</summary>
    public static string? Correo(IMemberAccessGate sesion)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        return sesion.IsAuthenticated && !string.IsNullOrWhiteSpace(sesion.CurrentMemberEmail)
            ? sesion.CurrentMemberEmail
            : null;
    }

    /// <summary>Los viajes de la sesión, el más reciente primero; sin sesión, ninguno.</summary>
    public Task<IReadOnlyList<TravelOrder>> DelViajeroAsync(IMemberAccessGate sesion, CancellationToken cancellationToken)
        => Correo(sesion) is { } correo
            ? _viajes.GetTripsAsync(correo, cancellationToken)
            : Task.FromResult<IReadOnlyList<TravelOrder>>([]);

    /// <summary>Un viaje para la sesión: no existe, es ajeno (de otro correo, o sin sesión), o leído.</summary>
    public async Task<(ResultadoDeLaLectura Resultado, TravelOrder? Viaje)> ViajeAsync(
        string referencia,
        IMemberAccessGate sesion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        var viaje = await _viajes.GetOrderAsync(referencia, cancellationToken).ConfigureAwait(false);
        if (viaje is null)
        {
            return (ResultadoDeLaLectura.NoExiste, null);
        }

        return TravelCartService.EsDelViajero(viaje.GuestEmail, Correo(sesion))
            ? (ResultadoDeLaLectura.Leida, viaje)
            : (ResultadoDeLaLectura.Ajena, null);
    }
}
