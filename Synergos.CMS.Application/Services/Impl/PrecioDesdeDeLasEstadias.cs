using System.Collections.Concurrent;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// El «desde» de las estadías (006, vuelta 4, D-006-P4): el precio más bajo por noche que cotiza el MISMO motor que cobra
/// (<see cref="IRoomAvailabilityProvider"/>) para 1 habitación y 2 adultos, no reembolsable incluida, en UNA noche de
/// referencia.
/// </summary>
/// <remarks>
/// <para><b>La noche de referencia</b> es la de MAÑANA en la hora del sitio (Bogotá), con salida al día siguiente: el
/// asistente de reserva no propone fechas (empieza con la entrada y la salida vacías), y su ocupación por defecto es una
/// habitación con dos adultos. Es la consulta que hace el asistente para esa noche, así que el precio de la tarjeta es el
/// que cotiza.</para>
///
/// <para><b>Se degrada por AUSENCIA.</b> Si el motor falla, si tarda más que <see cref="Plazo"/> o si esa noche la
/// estadía no tiene cupo, no hay «desde» y la página sale igual, sin precio.</para>
///
/// <para><b>Una consulta por noche.</b> El motor da en una consulta las ofertas de todas las habitaciones, y cada estadía
/// toma las de sus códigos. Lo cotizado se guarda <see cref="Vigencia"/> con la estadía y la noche en la llave: a
/// medianoche cambia la noche, y con ella la llave. Lo que falló no se guarda, y la siguiente página vuelve a
/// preguntar.</para>
/// </remarks>
public sealed class PrecioDesdeDeLasEstadias
{
    /// <summary>Cuánto se espera al motor antes de pintar la página sin precio.</summary>
    public static readonly TimeSpan PlazoPorDefecto = TimeSpan.FromSeconds(2);

    /// <summary>Cuánto vale lo cotizado para una estadía y una noche.</summary>
    public static readonly TimeSpan VigenciaPorDefecto = TimeSpan.FromMinutes(10);

    /// <summary>Los adultos de la única habitación que se cotiza: los que trae el asistente por defecto.</summary>
    public const int Adultos = 2;

    private readonly IRoomAvailabilityProvider _motor;
    private readonly IPriceFormatter _precios;
    private readonly TimeProvider _reloj;
    private readonly TimeZoneInfo _zona;
    private readonly ConcurrentDictionary<(string Estadia, DateOnly Noche), Cotizado> _cotizados = new();

    /// <param name="zona">La hora del sitio. Sin ella, la de Bogotá (<see cref="ZonaDeBogota"/>).</param>
    public PrecioDesdeDeLasEstadias(
        IRoomAvailabilityProvider motor,
        IPriceFormatter precios,
        TimeProvider? reloj = null,
        TimeZoneInfo? zona = null,
        TimeSpan? plazo = null,
        TimeSpan? vigencia = null)
    {
        _motor = motor ?? throw new ArgumentNullException(nameof(motor));
        _precios = precios ?? throw new ArgumentNullException(nameof(precios));
        _reloj = reloj ?? TimeProvider.System;
        _zona = zona ?? ZonaDeBogota();
        Plazo = plazo is { } p && p > TimeSpan.Zero ? p : PlazoPorDefecto;
        Vigencia = vigencia is { } v && v > TimeSpan.Zero ? v : VigenciaPorDefecto;
    }

    /// <summary>Cuánto se espera al motor.</summary>
    public TimeSpan Plazo { get; }

    /// <summary>Cuánto vale lo cotizado.</summary>
    public TimeSpan Vigencia { get; }

    /// <summary>La hora de Bogotá: la del sistema si la conoce, y si no, UTC-5 (Colombia no cambia la hora).</summary>
    public static TimeZoneInfo ZonaDeBogota()
        => TimeZoneInfo.TryFindSystemTimeZoneById("America/Bogota", out var zona)
            ? zona
            : TimeZoneInfo.CreateCustomTimeZone("America/Bogota", TimeSpan.FromHours(-5), "Bogotá", "Bogotá");

    /// <summary>La noche que se cotiza: la entrada es mañana en la hora del sitio.</summary>
    public DateOnly Noche() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_reloj.GetUtcNow(), _zona).DateTime).AddDays(1);

    /// <summary>La consulta al motor para <paramref name="noche"/>: una noche, una habitación, dos adultos.</summary>
    public static AvailabilityQuery Consulta(DateOnly noche)
        => new(noche, noche.AddDays(1), new[] { new RoomOccupancy(Adultos, Array.Empty<int>()) });

    /// <summary>
    /// El «desde» de cada estadía de <paramref name="estadias"/> que lo tiene, por su id. Una estadía sin habitaciones,
    /// sin cupo esa noche o con el motor caído no aparece.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, Precio>> DeAsync(
        IEnumerable<StayDetail> estadias,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(estadias);
        var noche = Noche();
        var ahora = _reloj.GetUtcNow();
        var desde = new Dictionary<string, Precio>(StringComparer.OrdinalIgnoreCase);
        var faltan = new List<StayDetail>();

        foreach (var estadia in estadias
            .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.StayId) && e.RoomTypeCodes is { Count: > 0 })
            .DistinctBy(e => Llave(e.StayId)))
        {
            if (_cotizados.TryGetValue((Llave(estadia.StayId), noche), out var cotizado) && cotizado.Vence > ahora)
            {
                if (cotizado.Precio is { } precio)
                {
                    desde[estadia.StayId] = precio;
                }
            }
            else
            {
                faltan.Add(estadia);
            }
        }

        if (faltan.Count == 0)
        {
            return desde;
        }

        var ofertas = await OfertasAsync(noche, cancellationToken).ConfigureAwait(false);
        if (ofertas is null)
        {
            return desde;
        }

        OlvidarNochesPasadas(noche);
        var vence = _reloj.GetUtcNow() + Vigencia;
        foreach (var estadia in faltan)
        {
            var precio = Minimo(estadia, ofertas);
            _cotizados[(Llave(estadia.StayId), noche)] = new Cotizado(precio, vence);
            if (precio is not null)
            {
                desde[estadia.StayId] = precio;
            }
        }

        return desde;
    }

    /// <summary>
    /// La oferta más barata de las habitaciones de <paramref name="estadia"/> con cupo, por noche (la consulta es de una).
    /// Con ofertas en dos monedas no hay «desde»: no se comparan montos de monedas distintas.
    /// </summary>
    internal Precio? Minimo(StayDetail estadia, IReadOnlyList<RoomOffer> ofertas)
    {
        var suyas = new HashSet<string>(estadia.RoomTypeCodes, StringComparer.OrdinalIgnoreCase);
        var conCupo = ofertas
            .Where(o => o is not null && suyas.Contains(o.RoomTypeCode) && o.RoomsLeft > 0 && o.TotalPrice > 0m)
            .ToList();
        if (conCupo.Count == 0
            || conCupo.Select(o => (o.Currency ?? string.Empty).Trim().ToUpperInvariant()).Distinct().Count() != 1)
        {
            return null;
        }

        var minima = conCupo.MinBy(o => o.TotalPrice)!;
        return new Precio(minima.TotalPrice, minima.Currency, _precios.Format(minima.TotalPrice, minima.Currency));
    }

    private async Task<IReadOnlyList<RoomOffer>?> OfertasAsync(DateOnly noche, CancellationToken cancellationToken)
    {
        using var plazo = new CancellationTokenSource(Plazo, _reloj);
        using var enlazado = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, plazo.Token);
        try
        {
            // WaitAsync corta también a un motor que no escucha su token.
            return await _motor.SearchAsync(Consulta(noche), enlazado.Token)
                .WaitAsync(enlazado.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private void OlvidarNochesPasadas(DateOnly noche)
    {
        foreach (var llave in _cotizados.Keys.Where(k => k.Noche < noche).ToList())
        {
            _cotizados.TryRemove(llave, out _);
        }
    }

    private static string Llave(string estadia) => estadia.Trim().ToLowerInvariant();

    private sealed record Cotizado(Precio? Precio, DateTimeOffset Vence);
}
