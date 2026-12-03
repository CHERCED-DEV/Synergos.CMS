using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Los viajes como pedidos genéricos (D-VERT-3.1b): <c>api/lecturas/viajes/pedidos</c> es «Mis viajes» y el seguimiento es
/// el timeline del viaje. Lee por <see cref="ViajesDelViajero"/>, lo mismo que la app.
/// </summary>
/// <remarks>
/// <para><b>Viajes reconoce por el correo</b>, así que sobrescribe <see cref="ILecturaDePedidos.DelMiembroAsync(IMemberAccessGate, CancellationToken)"/>;
/// con la clave sola no hay a quién leer.</para>
///
/// <para>Cada parte del viaje (hotel, vuelo, auto) es una línea, al precio con que se reservó. No salen el nombre ni el
/// correo del checkout. Un viaje se cancela entero desde «Mis viajes», no parte por parte: por eso ninguna línea se
/// «devuelve» como una compra.</para>
///
/// <para>Las etapas son las del timeline del viaje (<see cref="TravelCartService.TravelPipeline"/>), las mismas que mueve
/// la operación; un viaje confirmado en parte o cancelado lo dice en su propia etapa.</para>
/// </remarks>
public sealed class LecturaDePedidosDeViajes : ILecturaDePedidos
{
    /// <summary>Por qué una parte del viaje no se «devuelve» como una compra.</summary>
    public const string SinDevolucion = "viajes.posventa_propia";

    private readonly ViajesDelViajero _viajes;
    private readonly IPriceFormatter _precios;

    /// <summary>Sobre los viajes de quien viaja.</summary>
    public LecturaDePedidosDeViajes(ViajesDelViajero viajes, IPriceFormatter precios)
    {
        _viajes = viajes ?? throw new ArgumentNullException(nameof(viajes));
        _precios = precios ?? throw new ArgumentNullException(nameof(precios));
    }

    /// <inheritdoc />
    public string Vertical => CatalogoDeEstadias.Vertical;

    /// <inheritdoc />
    /// <remarks>Con la clave sola no se sabe de qué correo son los viajes: ninguno.</remarks>
    public Task<IReadOnlyList<PedidoDelMiembro>> DelMiembroAsync(Guid miembro, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<PedidoDelMiembro>>([]);

    /// <inheritdoc />
    public async Task<IReadOnlyList<PedidoDelMiembro>> DelMiembroAsync(IMemberAccessGate sesion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        var viajes = await _viajes.DelViajeroAsync(sesion, cancellationToken).ConfigureAwait(false);
        return viajes.Select(Pedido).ToList();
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

        var (resultado, viaje) = await _viajes.ViajeAsync(referencia.Trim(), sesion, cancellationToken).ConfigureAwait(false);
        if (resultado == ResultadoDeLaLectura.NoExiste)
        {
            return LecturaPorReferencia.NoExiste<SeguimientoDelPedido>();
        }

        if (resultado == ResultadoDeLaLectura.Ajena || viaje is null)
        {
            return LecturaPorReferencia.Ajena<SeguimientoDelPedido>();
        }

        var etapas = Etapas(viaje);
        return LecturaPorReferencia.Leida(new SeguimientoDelPedido(
            Referencia: viaje.OrderRef,
            Numero: Numero(viaje),
            Estado: Estado(viaje.Status),
            EtapaActual: etapas.FirstOrDefault(e => e.Estado == "actual")?.Clave,
            Etapas: etapas));
    }

    private static List<EtapaDelSeguimiento> Etapas(TravelOrder viaje)
    {
        var estado = viaje.Status;
        var pendiente = string.Equals(estado, "PendingPayment", StringComparison.Ordinal);
        var etapas = new List<EtapaDelSeguimiento>
        {
            new("reservado", "Reservado", pendiente ? "actual" : "hecha", viaje.CreatedAt, null),
        };

        if (string.Equals(estado, "Cancelled", StringComparison.Ordinal))
        {
            etapas.Add(new EtapaDelSeguimiento("cancelado", "Cancelado", "actual", viaje.UpdatedAt, null));
            return etapas;
        }

        if (string.Equals(estado, "Partial", StringComparison.Ordinal))
        {
            etapas.Add(new EtapaDelSeguimiento(
                "parcial", "Confirmado en parte", "actual", viaje.UpdatedAt, "Lo que no se pudo confirmar se devolvió."));
            return etapas;
        }

        var actual = pendiente ? null : viaje.CurrentStage ?? TravelCartService.StageConfirmed;
        var indice = actual is null
            ? -1
            : TravelCartService.TravelPipeline.ToList().FindIndex(e => string.Equals(e.Stage, actual, StringComparison.Ordinal));
        for (var i = 0; i < TravelCartService.TravelPipeline.Count; i++)
        {
            var etapa = TravelCartService.TravelPipeline[i];
            var cual = indice < 0 || i > indice ? "pendiente" : i == indice ? "actual" : "hecha";
            etapas.Add(new EtapaDelSeguimiento(etapa.Stage, etapa.Label, cual, null, null));
        }

        return etapas;
    }

    private PedidoDelMiembro Pedido(TravelOrder viaje) => new(
        Referencia: viaje.OrderRef,
        Numero: Numero(viaje),
        Estado: Estado(viaje.Status),
        Fecha: viaje.CreatedAt,
        Total: new Precio(viaje.Total, viaje.Currency, _precios.Format(viaje.Total, viaje.Currency)),
        Lineas: viaje.Items
            .Select(parte => new LineaDelPedido(
                Id: string.IsNullOrWhiteSpace(parte.ReservationId) ? parte.OfferId : parte.ReservationId,
                ElementoId: parte.OfferId,
                OpcionId: null,
                Titulo: parte.Label,
                Cantidad: 1,
                Unitario: new Precio(parte.Price, parte.Currency, _precios.Format(parte.Price, parte.Currency)),
                Total: new Precio(parte.Price, parte.Currency, _precios.Format(parte.Price, parte.Currency)),
                PuedeDevolverse: false,
                MotivoSinDevolucion: SinDevolucion))
            .ToList());

    private static string Numero(TravelOrder viaje)
        => string.IsNullOrWhiteSpace(viaje.ConfirmationCode) ? viaje.OrderRef : viaje.ConfirmationCode;

    private static string Estado(string estado) => estado switch
    {
        "PendingPayment" => "pendiente_de_pago",
        "Confirmed" => "confirmado",
        "Partial" => "confirmado_en_parte",
        "Cancelled" => "cancelado",
        _ => estado.ToLowerInvariant(),
    };
}
