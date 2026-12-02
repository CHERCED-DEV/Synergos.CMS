using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Las compras de entradas como pedidos genéricos (D-VERT-3.1b): <c>api/lecturas/eventos/pedidos</c>. Lee por
/// <see cref="EntradasDelAsistente"/>, lo mismo que «Mis entradas»: cada compra, con SÓLO las entradas de las que la
/// persona es portadora, al precio que se pagó.
/// </summary>
/// <remarks>
/// <para><b>Eventos reconoce por el correo</b>, así que sobrescribe <see cref="ILecturaDePedidos.DelMiembroAsync(IMemberAccessGate, CancellationToken)"/>;
/// con la clave sola no hay a quién leer.</para>
///
/// <para><b>Sin el QR.</b> La entrada lleva un token que es su credencial; aquí no sale. Tampoco el nombre ni el correo
/// de los demás asistentes de la compra: cada quien ve sus entradas.</para>
///
/// <para>Hoy una entrada no se devuelve (la posventa común lo resolverá); el seguimiento dice si la compra está
/// confirmada y si las entradas ya ingresaron.</para>
/// </remarks>
public sealed class LecturaDePedidosDeEventos : ILecturaDePedidos
{
    /// <summary>Por qué una entrada no se devuelve todavía.</summary>
    public const string SinDevolucion = "eventos.sin_devolucion";

    private readonly EntradasDelAsistente _entradas;
    private readonly IEventCatalogProvider _eventos;
    private readonly IPriceFormatter _precios;

    /// <summary>Sobre las entradas del asistente y la agenda, de donde sale el nombre del evento.</summary>
    public LecturaDePedidosDeEventos(EntradasDelAsistente entradas, IEventCatalogProvider eventos, IPriceFormatter precios)
    {
        _entradas = entradas ?? throw new ArgumentNullException(nameof(entradas));
        _eventos = eventos ?? throw new ArgumentNullException(nameof(eventos));
        _precios = precios ?? throw new ArgumentNullException(nameof(precios));
    }

    /// <inheritdoc />
    public string Vertical => CatalogoDeEventos.Vertical;

    /// <inheritdoc />
    /// <remarks>Con la clave sola no se sabe de qué correo son las entradas: ninguna.</remarks>
    public Task<IReadOnlyList<PedidoDelMiembro>> DelMiembroAsync(Guid miembro, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<PedidoDelMiembro>>([]);

    /// <inheritdoc />
    public async Task<IReadOnlyList<PedidoDelMiembro>> DelMiembroAsync(IMemberAccessGate sesion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        var compras = await _entradas.ComprasAsync(sesion, cancellationToken).ConfigureAwait(false);
        var titulos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pedidos = new List<PedidoDelMiembro>(compras.Count);
        foreach (var compra in compras)
        {
            var evento = await TituloAsync(compra.EventId, titulos, cancellationToken).ConfigureAwait(false);
            pedidos.Add(Pedido(compra, evento));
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

        var (resultado, compra) = await _entradas.CompraAsync(referencia.Trim(), sesion, cancellationToken).ConfigureAwait(false);
        if (resultado == ResultadoDeLaLectura.NoExiste)
        {
            return LecturaPorReferencia.NoExiste<SeguimientoDelPedido>();
        }

        if (resultado == ResultadoDeLaLectura.Ajena || compra is null)
        {
            return LecturaPorReferencia.Ajena<SeguimientoDelPedido>();
        }

        var ingresaron = compra.Units.All(u => u.CheckedIn);
        var etapas = new List<EtapaDelSeguimiento>
        {
            new("compra", "Compra", "hecha", compra.CreatedAt, null),
            new("confirmada", "Confirmada", ingresaron ? "hecha" : "actual", null, null),
            new("ingreso", "Ingreso al evento", ingresaron ? "actual" : "pendiente", null, null),
        };
        return LecturaPorReferencia.Leida(new SeguimientoDelPedido(
            Referencia: compra.OrderRef,
            Numero: compra.OrderRef,
            Estado: ingresaron ? "ingreso" : "confirmada",
            EtapaActual: ingresaron ? "ingreso" : "confirmada",
            Etapas: etapas));
    }

    private PedidoDelMiembro Pedido(PersistedEventOrder compra, string evento)
    {
        var moneda = compra.Units.Count > 0 ? compra.Units[0].Currency : compra.Currency;
        var total = compra.Units.Sum(u => u.Price);
        return new PedidoDelMiembro(
            Referencia: compra.OrderRef,
            Numero: compra.OrderRef,
            Estado: compra.Units.All(u => u.CheckedIn) ? "ingreso" : "confirmada",
            Fecha: compra.CreatedAt,
            Total: new Precio(total, moneda, _precios.Format(total, moneda)),
            Lineas: compra.Units
                .Select(u => new LineaDelPedido(
                    Id: u.ReservationId,
                    ElementoId: compra.EventId,
                    OpcionId: u.TierCode,
                    Titulo: string.IsNullOrWhiteSpace(u.Seat) ? $"{evento} · {u.TierName}" : $"{evento} · {u.TierName} · {u.Seat}",
                    Cantidad: 1,
                    Unitario: new Precio(u.Price, u.Currency, _precios.Format(u.Price, u.Currency)),
                    Total: new Precio(u.Price, u.Currency, _precios.Format(u.Price, u.Currency)),
                    PuedeDevolverse: false,
                    MotivoSinDevolucion: SinDevolucion))
                .ToList());
    }

    private async Task<string> TituloAsync(string eventId, Dictionary<string, string> titulos, CancellationToken cancellationToken)
    {
        if (titulos.TryGetValue(eventId, out var titulo))
        {
            return titulo;
        }

        var evento = await _eventos.GetEventAsync(eventId, cancellationToken).ConfigureAwait(false);
        titulo = evento?.Summary.Title is { Length: > 0 } t ? t : eventId;
        titulos[eventId] = titulo;
        return titulo;
    }
}
