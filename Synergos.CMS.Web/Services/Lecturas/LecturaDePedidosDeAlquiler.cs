using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Los alquileres como pedidos genéricos (D-VERT-3.1b): <c>api/lecturas/alquiler/pedidos</c> es «Mis alquileres» y el
/// seguimiento es el estado de un contrato. Lee por <see cref="AlquileresDelCliente"/>, lo mismo que la app.
/// </summary>
/// <remarks>
/// <para><b>Un contrato ajeno no existe</b> (la regla de la app: 404, para que un id no se tantee), y sin sesión tampoco
/// se lee uno.</para>
///
/// <para>La línea es el equipo, con sus unidades y el total del alquiler. Lo que se hace después con un alquiler
/// —cancelarlo, devolver el equipo— va por sus propios flujos, no como una devolución de compra.</para>
/// </remarks>
public sealed class LecturaDePedidosDeAlquiler : ILecturaDePedidos
{
    /// <summary>Por qué un alquiler no se «devuelve» como una compra.</summary>
    public const string SinDevolucion = "alquiler.posventa_propia";

    private readonly AlquileresDelCliente _alquileres;
    private readonly IPriceFormatter _precios;

    /// <summary>Sobre los alquileres del cliente.</summary>
    public LecturaDePedidosDeAlquiler(AlquileresDelCliente alquileres, IPriceFormatter precios)
    {
        _alquileres = alquileres ?? throw new ArgumentNullException(nameof(alquileres));
        _precios = precios ?? throw new ArgumentNullException(nameof(precios));
    }

    /// <inheritdoc />
    public string Vertical => CatalogoDeAlquiler.Vertical;

    /// <inheritdoc />
    public async Task<IReadOnlyList<PedidoDelMiembro>> DelMiembroAsync(Guid miembro, CancellationToken cancellationToken = default)
    {
        var contratos = await _alquileres.DelMiembroAsync(miembro, cancellationToken).ConfigureAwait(false);
        return contratos.Select(Pedido).ToList();
    }

    /// <inheritdoc />
    public async Task<LecturaPorReferencia<SeguimientoDelPedido>> SeguimientoAsync(
        string referencia,
        IMemberAccessGate sesion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        if (string.IsNullOrWhiteSpace(referencia) || !sesion.IsAuthenticated)
        {
            return LecturaPorReferencia.NoExiste<SeguimientoDelPedido>();
        }

        var leido = await _alquileres.ContratoAsync(referencia.Trim(), sesion, cancellationToken).ConfigureAwait(false);
        if (leido.Contrato is not { } contrato)
        {
            return LecturaPorReferencia.NoExiste<SeguimientoDelPedido>();
        }

        var estado = Estado(contrato.Estado);
        var e = contrato.Estado;
        var etapas = new List<EtapaDelSeguimiento>
        {
            new("reservado", "Reservado", e == RentalState.Reserved ? "actual" : "hecha", contrato.IssuedUtc, null),
        };
        if (e == RentalState.Cancelled)
        {
            etapas.Add(new EtapaDelSeguimiento("cancelado", "Cancelado", "actual", null, null));
        }
        else
        {
            etapas.Add(new EtapaDelSeguimiento(
                "devolucion_declarada", "Devolución declarada",
                e == RentalState.Declared ? "actual" : e == RentalState.Returned ? "hecha" : "pendiente",
                e is RentalState.Declared or RentalState.Returned ? contrato.DeclaradaUtc : null,
                null));
            etapas.Add(new EtapaDelSeguimiento(
                "devuelto", "Devuelto",
                e == RentalState.Returned ? "actual" : "pendiente",
                e == RentalState.Returned ? contrato.Desenlace?.ConfirmadoUtc : null,
                null));
        }

        return LecturaPorReferencia.Leida(new SeguimientoDelPedido(
            Referencia: contrato.RentalId,
            Numero: contrato.RentalId,
            Estado: estado,
            EtapaActual: etapas.First(e => e.Estado == "actual").Clave,
            Etapas: etapas));
    }

    private PedidoDelMiembro Pedido(RentalAgreement contrato)
    {
        var total = new Precio(contrato.RentalTotal, contrato.Currency, _precios.Format(contrato.RentalTotal, contrato.Currency));
        var unidades = Math.Max(1, contrato.Quantity);
        var unitario = contrato.RentalTotal / unidades;
        return new PedidoDelMiembro(
            Referencia: contrato.RentalId,
            Numero: contrato.RentalId,
            Estado: Estado(contrato.Estado),
            Fecha: contrato.IssuedUtc,
            Total: total,
            Lineas:
            [
                new LineaDelPedido(
                    Id: contrato.EquipmentId,
                    ElementoId: contrato.EquipmentId,
                    OpcionId: null,
                    Titulo: contrato.EquipmentName,
                    Cantidad: unidades,
                    Unitario: new Precio(unitario, contrato.Currency, _precios.Format(unitario, contrato.Currency)),
                    Total: total,
                    PuedeDevolverse: false,
                    MotivoSinDevolucion: SinDevolucion),
            ]);
    }

    private static string Estado(RentalState estado) => estado switch
    {
        RentalState.Reserved => "reservado",
        RentalState.Returned => "devuelto",
        RentalState.Declared => "devolucion_declarada",
        RentalState.Cancelled => "cancelado",
        _ => estado.ToString().ToLowerInvariant(),
    };
}
