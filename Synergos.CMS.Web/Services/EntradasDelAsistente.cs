using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services;

/// <summary>
/// Las entradas de quien asiste: lo «mío» de Eventos (D-VERT-3.1b). Lo usan «Mis entradas» (<c>EventosController</c>) y la
/// lectura genérica de pedidos; qué entrada es de quién lo decide <see cref="EventTicketLedger.ComprasDelTitularAsync"/>.
/// </summary>
/// <remarks>
/// <para><b>Quién asiste es el correo de la sesión</b>: las entradas se compran o se reciben a un correo. Antes de leer se
/// reconcilian las compras de la puerta que son del MIEMBRO —por su clave, el sujeto con que la puerta abrió la compra—,
/// no las de su correo: un correo lo escribe cualquiera en un checkout anónimo.</para>
///
/// <para><b>Una compra donde la persona no tiene ninguna entrada es ajena</b>, y una que la tiene se lee sólo con las
/// suyas. El QR de una entrada no sale de aquí: es su credencial y la sirve «Mis entradas», no una lectura.</para>
/// </remarks>
public sealed class EntradasDelAsistente
{
    private readonly EventTicketLedger _ledger;
    private readonly ArtefactoDeEventos? _artefacto;

    /// <summary>Sobre el registro de entradas y, si el sitio vende por la puerta, su artefacto.</summary>
    public EntradasDelAsistente(EventTicketLedger ledger, ArtefactoDeEventos? artefacto = null)
    {
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _artefacto = artefacto;
    }

    /// <summary>El correo de quien asiste, o nulo sin sesión o sin correo.</summary>
    public static string? Correo(IMemberAccessGate sesion)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        return sesion.IsAuthenticated && !string.IsNullOrWhiteSpace(sesion.CurrentMemberEmail)
            ? sesion.CurrentMemberEmail
            : null;
    }

    /// <summary>Trae de la puerta las compras del miembro de la sesión que el orquestador ya cerró; sin puerta, nada.</summary>
    public static Task ReconciliarAsync(ArtefactoDeEventos? artefacto, IMemberAccessGate sesion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        if (artefacto is null || sesion.CurrentMemberKey is not { } clave || clave == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        var miembro = clave.ToString("n");
        return artefacto.ReconciliarAsync(o => string.Equals(o.BuyerId, miembro, StringComparison.Ordinal), cancellationToken);
    }

    /// <summary>Las compras de la sesión, reconciliadas, con sólo sus entradas.</summary>
    public async Task<IReadOnlyList<PersistedEventOrder>> ComprasAsync(IMemberAccessGate sesion, CancellationToken cancellationToken)
    {
        if (Correo(sesion) is not { } correo)
        {
            return [];
        }

        await ReconciliarAsync(_artefacto, sesion, cancellationToken).ConfigureAwait(false);
        return await _ledger.ComprasDelTitularAsync(correo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Una compra para la sesión: no existe (o no está confirmada), es ajena, o leída con sólo sus entradas.</summary>
    public async Task<(ResultadoDeLaLectura Resultado, PersistedEventOrder? Compra)> CompraAsync(
        string referencia,
        IMemberAccessGate sesion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        await ReconciliarAsync(_artefacto, sesion, cancellationToken).ConfigureAwait(false);
        var compra = await _ledger.LoadAsync(referencia, cancellationToken).ConfigureAwait(false);
        if (compra is null || compra.Status != EventOrderStatus.Confirmed)
        {
            return (ResultadoDeLaLectura.NoExiste, null);
        }

        var mia = Correo(sesion) is { } correo ? EventTicketLedger.DelTitular(compra, correo) : null;
        return mia is { Units.Count: > 0 }
            ? (ResultadoDeLaLectura.Leida, mia)
            : (ResultadoDeLaLectura.Ajena, null);
    }
}
