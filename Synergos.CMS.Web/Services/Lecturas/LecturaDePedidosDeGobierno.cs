using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Services.Gobierno;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Las solicitudes del ciudadano como pedidos genéricos (D-VERT-3.1b): <c>api/lecturas/gobierno/pedidos</c> es su carpeta
/// y el seguimiento es la línea de tiempo de un expediente. Lee por <see cref="SolicitudesDelCiudadano"/>, lo mismo que la
/// carpeta de la app: la misma reconciliación con la puerta y la misma regla de ajeno.
/// </summary>
/// <remarks>
/// <para><b>Sin sesión no se lee un expediente</b>, a diferencia de un pedido de la tienda: el radicado no es una
/// credencial (la carpeta pide sesión). Uno que existe es, para quien no la tiene, ajeno.</para>
///
/// <para>La línea del pedido es el trámite, con su tasa; no se devuelve por aquí. Un hito pendiente va sin fecha: la que
/// trae es la de radicación, que no es la suya.</para>
/// </remarks>
public sealed class LecturaDePedidosDeGobierno : ILecturaDePedidos
{
    /// <summary>Por qué la tasa de un trámite no se pide devolver desde la carpeta.</summary>
    public const string SinDevolucion = "gobierno.sin_devolucion";

    private readonly SolicitudesDelCiudadano _solicitudes;
    private readonly ICaseTrackingProvider _tracking;
    private readonly IPriceFormatter _precios;

    /// <summary>Sobre las solicitudes del ciudadano y el seguimiento de expedientes.</summary>
    public LecturaDePedidosDeGobierno(SolicitudesDelCiudadano solicitudes, ICaseTrackingProvider tracking, IPriceFormatter precios)
    {
        _solicitudes = solicitudes ?? throw new ArgumentNullException(nameof(solicitudes));
        _tracking = tracking ?? throw new ArgumentNullException(nameof(tracking));
        _precios = precios ?? throw new ArgumentNullException(nameof(precios));
    }

    /// <inheritdoc />
    public string Vertical => CatalogoDeGobierno.Vertical;

    /// <inheritdoc />
    public async Task<IReadOnlyList<PedidoDelMiembro>> DelMiembroAsync(Guid miembro, CancellationToken cancellationToken = default)
    {
        var carpeta = await _solicitudes.DelMiembroAsync(miembro, cancellationToken).ConfigureAwait(false);
        var pedidos = new List<PedidoDelMiembro>(carpeta.Count);
        foreach (var item in carpeta)
        {
            // La bandeja no trae la moneda ni el trámite: los dice el expediente.
            var expediente = await _tracking.GetCaseAsync(item.CaseId, cancellationToken).ConfigureAwait(false);
            var moneda = expediente?.Currency;
            var tasa = ImporteDe(item.FeeMinor, moneda);
            pedidos.Add(new PedidoDelMiembro(
                Referencia: item.CaseId,
                Numero: item.Radicado,
                Estado: GovStatusSlugs.ToSlug(item.Status),
                Fecha: item.RadicadoAt,
                Total: tasa,
                Lineas:
                [
                    new LineaDelPedido(
                        Id: expediente?.TramiteId ?? item.CaseId,
                        ElementoId: expediente?.TramiteId ?? string.Empty,
                        OpcionId: null,
                        Titulo: item.TramiteName,
                        Cantidad: 1,
                        Unitario: tasa,
                        Total: tasa,
                        PuedeDevolverse: false,
                        MotivoSinDevolucion: SinDevolucion),
                ]));
        }

        return pedidos;
    }

    /// <inheritdoc />
    public async Task<LecturaPorReferencia<SeguimientoDelPedido>> SeguimientoAsync(
        string referencia,
        IMemberAccessGate sesion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        if (string.IsNullOrWhiteSpace(referencia))
        {
            return LecturaPorReferencia.NoExiste<SeguimientoDelPedido>();
        }

        if (!sesion.IsAuthenticated || sesion.CurrentMemberKey is not Guid miembro)
        {
            return await _tracking.GetCaseAsync(referencia.Trim(), cancellationToken).ConfigureAwait(false) is null
                ? LecturaPorReferencia.NoExiste<SeguimientoDelPedido>()
                : LecturaPorReferencia.Ajena<SeguimientoDelPedido>();
        }

        var leido = await _solicitudes.ExpedienteAsync(
            referencia.Trim(), miembro, sesion.HasAnyRole(SolicitudesDelCiudadano.LeenCualquiera), cancellationToken).ConfigureAwait(false);
        if (leido.Resultado == ResultadoDeLaLectura.NoExiste)
        {
            return LecturaPorReferencia.NoExiste<SeguimientoDelPedido>();
        }

        if (leido.Resultado == ResultadoDeLaLectura.Ajena || leido.Detalle is not { } expediente)
        {
            return LecturaPorReferencia.Ajena<SeguimientoDelPedido>();
        }

        var etapas = expediente.Timeline
            .Select(h => new EtapaDelSeguimiento(
                Clave: h.Id,
                Titulo: h.Label,
                Estado: h.State switch { "done" => "hecha", "current" => "actual", _ => "pendiente" },
                Fecha: h.State == "pending" ? null : h.Date,
                Nota: string.IsNullOrWhiteSpace(h.Note) ? null : h.Note))
            .ToList();
        return LecturaPorReferencia.Leida(new SeguimientoDelPedido(
            Referencia: expediente.CaseId,
            Numero: expediente.Radicado,
            Estado: GovStatusSlugs.ToSlug(expediente.Status),
            EtapaActual: expediente.Timeline.FirstOrDefault(h => h.State == "current")?.Id,
            Etapas: etapas));
    }

    private Precio ImporteDe(decimal monto, string? moneda)
    {
        var importe = Math.Max(0m, monto);
        var codigo = string.IsNullOrWhiteSpace(moneda) ? "COP" : moneda.Trim();
        return new Precio(importe, codigo, _precios.Format(importe, codigo));
    }
}
