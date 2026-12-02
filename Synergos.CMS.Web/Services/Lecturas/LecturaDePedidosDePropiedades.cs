using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Las visitas a inmuebles como pedidos genéricos (D-VERT-3.1b): <c>api/lecturas/propiedades/pedidos</c> es «Mis visitas»,
/// y el seguimiento es el estado de una. Qué visita es de quién lo decide <see cref="RealtyVisitLedger.EsDe"/>, lo mismo
/// que «Mis visitas» de la app.
/// </summary>
/// <remarks>
/// <para><b>Propiedades reconoce por el correo</b> de la sesión, así que sobrescribe la lectura con la sesión.</para>
///
/// <para><b>Una visita no se cobra</b>: el total es cero, y no hay devolución. El teléfono y el nombre de quien agenda no
/// salen; la línea es el inmueble con la hora de la visita.</para>
/// </remarks>
public sealed class LecturaDePedidosDePropiedades : ILecturaDePedidos
{
    /// <summary>Por qué una visita no se devuelve: no se cobró.</summary>
    public const string SinDevolucion = "propiedades.visita_sin_cobro";

    private readonly RealtyVisitLedger _visitas;
    private readonly IPropertyCatalogProvider _inmuebles;
    private readonly IPriceFormatter _precios;

    /// <summary>Sobre el registro de visitas y el catálogo, de donde sale el nombre del inmueble.</summary>
    public LecturaDePedidosDePropiedades(RealtyVisitLedger visitas, IPropertyCatalogProvider inmuebles, IPriceFormatter precios)
    {
        _visitas = visitas ?? throw new ArgumentNullException(nameof(visitas));
        _inmuebles = inmuebles ?? throw new ArgumentNullException(nameof(inmuebles));
        _precios = precios ?? throw new ArgumentNullException(nameof(precios));
    }

    /// <summary>El correo de quien visita, o nulo sin sesión: la misma regla que la app.</summary>
    public static string? Correo(IMemberAccessGate sesion)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        return sesion.IsAuthenticated && !string.IsNullOrWhiteSpace(sesion.CurrentMemberEmail) ? sesion.CurrentMemberEmail : null;
    }

    /// <inheritdoc />
    public string Vertical => CatalogoDePropiedades.Vertical;

    /// <inheritdoc />
    /// <remarks>Con la clave sola no se sabe de qué correo son las visitas: ninguna.</remarks>
    public Task<IReadOnlyList<PedidoDelMiembro>> DelMiembroAsync(Guid miembro, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<PedidoDelMiembro>>([]);

    /// <inheritdoc />
    public async Task<IReadOnlyList<PedidoDelMiembro>> DelMiembroAsync(IMemberAccessGate sesion, CancellationToken cancellationToken = default)
    {
        if (Correo(sesion) is not { } correo)
        {
            return [];
        }

        var visitas = await _visitas.ForVisitorAsync(correo, cancellationToken).ConfigureAwait(false);
        var titulos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pedidos = new List<PedidoDelMiembro>(visitas.Count);
        foreach (var visita in visitas)
        {
            pedidos.Add(Pedido(visita, await TituloAsync(visita.ListingId, titulos, cancellationToken).ConfigureAwait(false)));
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
        var visita = string.IsNullOrWhiteSpace(referencia)
            ? null
            : await _visitas.GetAsync(referencia.Trim(), cancellationToken).ConfigureAwait(false);
        if (visita is null)
        {
            return LecturaPorReferencia.NoExiste<SeguimientoDelPedido>();
        }

        if (!RealtyVisitLedger.EsDe(visita, Correo(sesion)))
        {
            return LecturaPorReferencia.Ajena<SeguimientoDelPedido>();
        }

        var cancelada = visita.Status.Contains("cancel", StringComparison.OrdinalIgnoreCase);
        var etapas = new List<EtapaDelSeguimiento>
        {
            new("agendada", "Agendada", "hecha", visita.BookedAtUtc, null),
            cancelada
                ? new EtapaDelSeguimiento("cancelada", "Cancelada", "actual", null, null)
                : new EtapaDelSeguimiento("visita", "Visita", "actual", visita.StartUtc, visita.Mode),
        };
        return LecturaPorReferencia.Leida(new SeguimientoDelPedido(
            Referencia: visita.VisitId,
            Numero: visita.VisitId,
            Estado: visita.Status,
            EtapaActual: cancelada ? "cancelada" : "visita",
            Etapas: etapas));
    }

    private PedidoDelMiembro Pedido(PersistedVisit visita, string inmueble)
    {
        var cero = new Precio(0m, "COP", _precios.Format(0m, "COP"));
        return new PedidoDelMiembro(
            Referencia: visita.VisitId,
            Numero: visita.VisitId,
            Estado: visita.Status,
            Fecha: visita.BookedAtUtc,
            Total: cero,
            Lineas:
            [
                new LineaDelPedido(
                    Id: visita.VisitId,
                    ElementoId: visita.ListingId,
                    OpcionId: visita.SlotId,
                    Titulo: inmueble,
                    Cantidad: 1,
                    Unitario: cero,
                    Total: cero,
                    PuedeDevolverse: false,
                    MotivoSinDevolucion: SinDevolucion),
            ]);
    }

    private async Task<string> TituloAsync(string listado, Dictionary<string, string> titulos, CancellationToken cancellationToken)
    {
        if (titulos.TryGetValue(listado, out var titulo))
        {
            return titulo;
        }

        var inmueble = await _inmuebles.GetListingAsync(listado, cancellationToken).ConfigureAwait(false);
        titulo = inmueble?.Summary.Title is { Length: > 0 } t ? t : listado;
        titulos[listado] = titulo;
        return titulo;
    }
}
