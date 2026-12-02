using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Gobierno;

/// <summary>
/// Las solicitudes de un ciudadano: lo «mío» de Gobierno, en UN sitio (D-VERT-3.1b). Lo usan la carpeta del ciudadano
/// (<c>GovController</c>) y la lectura genérica de pedidos, así que las dos dicen lo mismo de quién es qué.
/// </summary>
/// <remarks>
/// <para><b>Antes de leer se reconcilia con la puerta.</b> Un expediente radicado por el orquestador vive en él hasta que
/// la carpeta lo trae; leer sin reconciliar listaría menos de lo que la persona radicó.</para>
///
/// <para><b>Ajeno</b>: el expediente no es de quien lee y quien lee no es del personal que puede leer cualquiera
/// (<c>admin</c>, como siempre en la carpeta).</para>
/// </remarks>
public sealed class SolicitudesDelCiudadano
{
    /// <summary>Los roles que leen el expediente de cualquiera, como los pide <see cref="IMemberAccessGate.HasAnyRole"/>.</summary>
    public const string LeenCualquiera = "admin";

    private readonly ICaseTrackingProvider _tracking;
    private readonly ArtefactoDelExpediente? _artefacto;

    /// <summary>Sobre el seguimiento de expedientes y, si el sitio va por la puerta, su artefacto.</summary>
    public SolicitudesDelCiudadano(ICaseTrackingProvider tracking, ArtefactoDelExpediente? artefacto = null)
    {
        _tracking = tracking ?? throw new ArgumentNullException(nameof(tracking));
        _artefacto = artefacto;
    }

    /// <summary>Si el expediente es ajeno para <paramref name="miembro"/>: ni es el dueño ni lee cualquiera.</summary>
    public static bool EsAjeno(CaseDetail expediente, Guid miembro, bool leeCualquiera)
    {
        ArgumentNullException.ThrowIfNull(expediente);
        return expediente.Citizen.MemberKey != miembro && !leeCualquiera;
    }

    /// <summary>Trae de la puerta los expedientes que cumplen <paramref name="losQueTocan"/>; sin puerta, nada.</summary>
    public Task ReconciliarAsync(Func<ExpedienteDeLaPuerta, bool> losQueTocan, CancellationToken cancellationToken)
        => _artefacto?.ReconciliarAsync(losQueTocan, cancellationToken) ?? Task.CompletedTask;

    /// <summary>
    /// El expediente al día con su proceso: uno de la puerta se relee después de que el artefacto lo pone al día; si la
    /// puerta no contesta, va el que hay y <c>AlDia</c> en falso.
    /// </summary>
    public async Task<(CaseDetail Detail, bool AlDia)> AlDiaAsync(CaseDetail expediente, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expediente);
        if (expediente.Camino != CaminoDelExpediente.Puerta || expediente.Radicacion is not { } radicacion)
        {
            return (expediente, true);
        }

        if (_artefacto is null || !await _artefacto.AlDiaAsync(radicacion, cancellationToken).ConfigureAwait(false))
        {
            return (expediente, false);
        }

        return (await _tracking.GetCaseAsync(expediente.CaseId, cancellationToken).ConfigureAwait(false) ?? expediente, true);
    }

    /// <summary>La carpeta del miembro: reconciliada con la puerta y leída por su dueño.</summary>
    public async Task<IReadOnlyList<CaseInboxItem>> DelMiembroAsync(Guid miembro, CancellationToken cancellationToken)
    {
        await ReconciliarAsync(e => e.Dueno == miembro, cancellationToken).ConfigureAwait(false);
        return await _tracking.ListForMemberAsync(miembro, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Un expediente para <paramref name="miembro"/>: no existe, es ajeno, o leído y al día.</summary>
    public async Task<ExpedienteLeido> ExpedienteAsync(string id, Guid miembro, bool leeCualquiera, CancellationToken cancellationToken)
    {
        await ReconciliarAsync(e => e.Dueno == miembro, cancellationToken).ConfigureAwait(false);
        var expediente = await _tracking.GetCaseAsync(id ?? string.Empty, cancellationToken).ConfigureAwait(false);
        if (expediente is null)
        {
            return new ExpedienteLeido(ResultadoDeLaLectura.NoExiste, null, false);
        }

        if (EsAjeno(expediente, miembro, leeCualquiera))
        {
            return new ExpedienteLeido(ResultadoDeLaLectura.Ajena, null, false);
        }

        var (alDia, alDiaConElProceso) = await AlDiaAsync(expediente, cancellationToken).ConfigureAwait(false);
        return new ExpedienteLeido(ResultadoDeLaLectura.Leida, alDia, alDiaConElProceso);
    }
}

/// <summary>Cómo terminó la lectura de un expediente y, si se leyó, el expediente y si está al día con su proceso.</summary>
public sealed record ExpedienteLeido(ResultadoDeLaLectura Resultado, CaseDetail? Detalle, bool AlDiaConElProceso);
