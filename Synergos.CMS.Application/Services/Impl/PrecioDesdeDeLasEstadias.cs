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
/// <para><b>Una consulta por noche.</b> El motor da en una consulta las ofertas de todas las habitaciones: cada estadía
/// toma las de sus códigos, y cada habitación las de su código (vuelta 5, D-006-P5 D2). Lo cotizado se guarda
/// <see cref="Vigencia"/> con la noche en la llave, y sirve a la vez a las estadías y a las habitaciones: a medianoche
/// cambia la noche, y con ella la llave. Lo que falló no se guarda, y la siguiente página vuelve a preguntar.</para>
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
    private readonly ConcurrentDictionary<DateOnly, Cotizado> _cotizados = new();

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
        var desde = new Dictionary<string, Precio>(StringComparer.OrdinalIgnoreCase);
        var conHabitaciones = estadias
            .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.StayId) && e.RoomTypeCodes is { Count: > 0 })
            .DistinctBy(e => Llave(e.StayId))
            .ToList();
        if (conHabitaciones.Count == 0
            || await OfertasDeLaNocheAsync(cancellationToken).ConfigureAwait(false) is not { } ofertas)
        {
            return desde;
        }

        foreach (var estadia in conHabitaciones)
        {
            if (Minimo(estadia, ofertas) is { } precio)
            {
                desde[estadia.StayId] = precio;
            }
        }

        return desde;
    }

    /// <summary>
    /// El «desde» de cada habitación de <paramref name="codigos"/> que lo tiene, por su código (vuelta 5, D-006-P5 D2): lo
    /// más barato de SUS tarifas en la misma noche, con la misma ocupación y la misma consulta que las estadías. Una
    /// habitación donde no caben dos adultos, sin cupo esa noche o con el motor caído no aparece: queda sin precio.
    /// </summary>
    /// <remarks>Que la habitación sea de su estadía lo decide quien pregunta (la fuente sólo da las declaradas).</remarks>
    public async Task<IReadOnlyDictionary<string, Precio>> DeLasHabitacionesAsync(
        IEnumerable<string> codigos,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(codigos);
        var desde = new Dictionary<string, Precio>(StringComparer.OrdinalIgnoreCase);
        var pedidos = codigos
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (pedidos.Count == 0
            || await OfertasDeLaNocheAsync(cancellationToken).ConfigureAwait(false) is not { } ofertas)
        {
            return desde;
        }

        foreach (var codigo in pedidos)
        {
            if (Minimo([codigo], ofertas) is { } precio)
            {
                desde[codigo] = precio;
            }
        }

        return desde;
    }

    /// <summary>
    /// La oferta más barata de las habitaciones de <paramref name="estadia"/> con cupo, por noche (la consulta es de una).
    /// Con ofertas en dos monedas no hay «desde»: no se comparan montos de monedas distintas.
    /// </summary>
    internal Precio? Minimo(StayDetail estadia, IReadOnlyList<RoomOffer> ofertas) => Minimo(estadia.RoomTypeCodes, ofertas);

    /// <summary>La oferta más barata con cupo de las habitaciones de <paramref name="codigos"/>, con la regla de arriba.</summary>
    internal Precio? Minimo(IEnumerable<string> codigos, IReadOnlyList<RoomOffer> ofertas)
    {
        var suyas = new HashSet<string>(codigos, StringComparer.OrdinalIgnoreCase);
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

    /// <summary>
    /// Las ofertas de la noche de referencia: las guardadas si aún valen, y si no, las que da el motor en UNA consulta. Lo
    /// que falló no se guarda: null, y la siguiente página vuelve a preguntar.
    /// </summary>
    private async Task<IReadOnlyList<RoomOffer>?> OfertasDeLaNocheAsync(CancellationToken cancellationToken)
    {
        var noche = Noche();
        if (_cotizados.TryGetValue(noche, out var cotizado) && cotizado.Vence > _reloj.GetUtcNow())
        {
            return cotizado.Ofertas;
        }

        if (await OfertasAsync(noche, cancellationToken).ConfigureAwait(false) is not { } ofertas)
        {
            return null;
        }

        OlvidarNochesPasadas(noche);
        var guardadas = ofertas.Where(o => o is not null).ToList();
        _cotizados[noche] = new Cotizado(guardadas, _reloj.GetUtcNow() + Vigencia);
        return guardadas;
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
        foreach (var llave in _cotizados.Keys.Where(k => k < noche).ToList())
        {
            _cotizados.TryRemove(llave, out _);
        }
    }

    private static string Llave(string estadia) => estadia.Trim().ToLowerInvariant();

    private sealed record Cotizado(IReadOnlyList<RoomOffer> Ofertas, DateTimeOffset Vence);
}
