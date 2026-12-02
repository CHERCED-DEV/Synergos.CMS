using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Web.Services;

/// <summary>
/// Los alquileres de quien alquila: lo «mío» de Alquiler, en UN sitio (D-VERT-3.1b). Lo usan «Mis alquileres» y el
/// contrato de la app (<c>AlquilerController</c>) y la lectura genérica de pedidos.
/// </summary>
/// <remarks>
/// <para><b>Quién alquila es la clave del miembro</b> (en formato <c>N</c>, la que lleva el contrato). Antes de listar se
/// reconcilia con la puerta: un alquiler pagado por el orquestador cuya pestaña se cerró se emite al leer (FR-020).</para>
///
/// <para><b>Un contrato ajeno no existe</b> para quien lo pide, salvo para el personal: la app contesta 404 y no 403, para
/// que un id de alquiler no se pueda tantear. La lectura genérica conserva esa regla.</para>
/// </remarks>
public sealed class AlquileresDelCliente
{
    /// <summary>Los roles del personal, que leen el contrato de cualquiera.</summary>
    public const string Personal = "admin";

    private readonly EquipmentAgreementLedger _ledger;
    private readonly ArtefactoDeAlquiler _artefacto;

    /// <summary>Sobre el registro de contratos y el artefacto de la puerta.</summary>
    public AlquileresDelCliente(EquipmentAgreementLedger ledger, ArtefactoDeAlquiler artefacto)
    {
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _artefacto = artefacto ?? throw new ArgumentNullException(nameof(artefacto));
    }

    /// <summary>Quién alquila: la clave del miembro de la sesión, o nulo sin sesión.</summary>
    public static string? Quien(IMemberAccessGate sesion)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        return sesion.IsAuthenticated && sesion.CurrentMemberKey is { } clave ? clave.ToString("N") : null;
    }

    /// <summary>Si el contrato es ajeno para la sesión: ni es de quien alquila ni lee el personal.</summary>
    public static bool EsAjeno(RentalAgreement contrato, IMemberAccessGate sesion)
    {
        ArgumentNullException.ThrowIfNull(contrato);
        ArgumentNullException.ThrowIfNull(sesion);
        return !sesion.HasAnyRole(Personal) && !string.Equals(contrato.RenterId, Quien(sesion), StringComparison.Ordinal);
    }

    /// <summary>Los contratos del miembro, reconciliados antes con la puerta.</summary>
    public async Task<IReadOnlyList<RentalAgreement>> DelMiembroAsync(Guid miembro, CancellationToken cancellationToken)
    {
        await _artefacto.ReconciliarAsync(miembro, cancellationToken).ConfigureAwait(false);
        return await _ledger.ListForAsync(miembro.ToString("N"), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Un contrato para la sesión: del registro o, si no está, de la puerta. Ajeno es como no existir. Si la puerta no lo
    /// pudo dar, va su respuesta para que la app diga por qué.
    /// </summary>
    public async Task<ContratoDelCliente> ContratoAsync(string rentalId, IMemberAccessGate sesion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        var contrato = await _ledger.GetAsync(rentalId, cancellationToken).ConfigureAwait(false);
        if (contrato is null && sesion.CurrentMemberKey is { } miembro)
        {
            var dePuerta = await _artefacto.ContratoAsync(rentalId, miembro, cancellationToken).ConfigureAwait(false);
            if (dePuerta.Contrato is null)
            {
                return new ContratoDelCliente(null, dePuerta);
            }

            contrato = dePuerta.Contrato;
        }

        return contrato is null || EsAjeno(contrato, sesion)
            ? new ContratoDelCliente(null, null)
            : new ContratoDelCliente(contrato, null);
    }
}

/// <summary>El contrato leído para la sesión, o la respuesta de la puerta cuando ella no lo pudo dar.</summary>
public sealed record ContratoDelCliente(RentalAgreement? Contrato, ContratoDeLaPuerta? DeLaPuerta);
