using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// Cuánto se vendió de cada localidad de un evento, según el libro de las compras, y lo que queda (D-VERT-2.2b).
/// </summary>
/// <remarks>
/// <para><b>Por qué existe.</b> Con el contenido del editor, <see cref="EventTier.Remaining"/> es el aforo entero: el
/// contenido declara cuánto HAY, no cuánto queda. La ficha decía 5.000 en un festival con entradas vendidas, y el freno
/// de la compra en proceso comparaba contra ese número, así que se podía vender de más.</para>
///
/// <para><b>Qué cuenta.</b> Las unidades de las órdenes confirmadas, más las pendientes cuyo apartado sigue vivo: dos
/// compradores que pagan a la vez la última entrada no pueden pasar los dos. Una pendiente más vieja que el apartado ya
/// no se puede confirmar, y una descartada no se completará: ninguna de las dos retiene cupo.</para>
///
/// <para><b>Se aplica al LEER, nunca en el catálogo.</b> La oferta que se publica en el orquestador lleva el
/// <c>Remaining</c> del catálogo como aforo, y el orquestador cuenta sus propias ventas: descontar allí restaría lo
/// vendido dos veces. Por eso esta pieza la usan la ficha y el freno, y el catálogo no la ve.</para>
/// </remarks>
public sealed class LoVendidoDelLibro
{
    private static readonly SemaphoreSlim[] Cerrojos = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private readonly EventTicketLedger _libro;
    private readonly TimeSpan _apartado;
    private readonly Func<DateTimeOffset> _ahora;

    /// <param name="libro">El registro de las compras de los dos caminos.</param>
    /// <param name="apartado">Cuánto dura vivo el apartado de una compra pendiente.</param>
    /// <param name="ahora">Reloj inyectable. Null ≡ el reloj real.</param>
    public LoVendidoDelLibro(EventTicketLedger libro, TimeSpan apartado, Func<DateTimeOffset>? ahora = null)
    {
        _libro = libro ?? throw new ArgumentNullException(nameof(libro));
        _apartado = apartado;
        _ahora = ahora ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// El cerrojo del evento: quien cuenta lo vendido para decidir una compra lo tiene hasta guardar su orden.
    /// </summary>
    /// <remarks>
    /// De proceso y estático, como los de las sagas del libro: el almacén de las compras es de una sola instancia, y
    /// dos motores sobre el mismo almacén no pueden creerse dueños del mismo aforo a la vez. Un número fijo: compartir
    /// uno entre dos eventos sólo los pone en fila.
    /// </remarks>
    public static SemaphoreSlim CerrojoDe(string eventId)
    {
        var clave = (eventId ?? string.Empty).Trim().ToUpperInvariant();
        return Cerrojos[(int)((uint)StringComparer.Ordinal.GetHashCode(clave) % (uint)Cerrojos.Length)];
    }

    /// <summary>Las unidades vendidas o apartadas de cada localidad del evento, por código.</summary>
    public async Task<IReadOnlyDictionary<string, int>> DelEventoAsync(string eventId, CancellationToken cancellationToken = default)
    {
        var vendido = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(eventId))
        {
            return vendido;
        }

        var ahora = _ahora();
        foreach (var orden in await _libro.LoadAllAsync(cancellationToken))
        {
            if (!string.Equals(orden.EventId, eventId.Trim(), StringComparison.OrdinalIgnoreCase) || !Retiene(orden, ahora))
            {
                continue;
            }

            foreach (var unidad in orden.Units)
            {
                vendido[unidad.TierCode] = vendido.GetValueOrDefault(unidad.TierCode) + 1;
            }
        }

        return vendido;
    }

    /// <summary>El evento con lo que queda de cada localidad: lo que ofrece el catálogo menos lo vendido, sin bajar de 0.</summary>
    public async Task<EventDetail> QuedanAsync(EventDetail evento, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(evento);
        return Descontar(evento, await DelEventoAsync(evento.Summary.Id, cancellationToken));
    }

    /// <summary>Lo que queda de cada localidad, con lo vendido ya contado.</summary>
    public static EventDetail Descontar(EventDetail evento, IReadOnlyDictionary<string, int> vendido)
    {
        ArgumentNullException.ThrowIfNull(evento);
        ArgumentNullException.ThrowIfNull(vendido);
        if (vendido.Count == 0 || evento.Tiers is null || evento.Tiers.Count == 0)
        {
            return evento;
        }

        return evento with
        {
            Tiers = evento.Tiers
                .Select(t => vendido.TryGetValue(t.Code, out var n) && n > 0
                    ? t with { Remaining = Math.Max(0, t.Remaining - n) }
                    : t)
                .ToList(),
        };
    }

    private bool Retiene(PersistedEventOrder orden, DateTimeOffset ahora) => orden.Status switch
    {
        EventOrderStatus.Confirmed => true,
        EventOrderStatus.Pending => orden.CreatedAt + _apartado > ahora,
        _ => false,
    };
}
