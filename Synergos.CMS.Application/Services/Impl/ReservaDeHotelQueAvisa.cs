using System.Globalization;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>Lo que devuelve una cancelación y lo que se retiene, con la regla del reembolso del motor.</summary>
public sealed record DevolucionDeLaReserva(decimal Devuelto, decimal Retenido)
{
    /// <summary>
    /// Reembolsable: el total menos la penalidad, nunca negativo. No reembolsable: nada, aunque la política diga una
    /// penalidad menor que el total —esa penalidad es simbólica en el stub; lo que manda es que no se devuelve—.
    /// </summary>
    public static DevolucionDeLaReserva De(decimal total, CancellationOutcome politica)
    {
        ArgumentNullException.ThrowIfNull(politica);
        var devuelto = politica.Refundable ? Math.Max(0m, total - politica.PenaltyAmount) : 0m;
        return new DevolucionDeLaReserva(devuelto, total - devuelto);
    }
}

/// <summary>
/// El correo de la reserva de hotel por la directa (006-viajes-hoteles, D-006-H2): al confirmar el cobro y al cancelar,
/// con el enlace firmado a «Mi reserva». Decora el motor —el del CMS o el que va a <c>Bff.Viajes</c>—, así que los dos
/// avisan igual y ninguno sabe de correos.
/// </summary>
/// <remarks>
/// <para>Antes no avisaba ninguno: el huésped se quedaba con el comprobante en pantalla y nada más. El aviso es
/// best-effort (<see cref="NotificationEmission"/>): un correo que no sale no deshace una reserva cobrada.</para>
/// <para>Se avisa sólo cuando el motor dice que ESTA llamada confirmó o canceló: el reintento de un pago ya confirmado
/// (<see cref="HotelPaymentOutcome.AlreadyConfirmed"/>) o la cancelación de lo ya cancelado no mandan otro correo, y
/// además el despachador deduplica por <c>{tipo}:{reserva}</c>.</para>
/// </remarks>
public sealed class ReservaDeHotelQueAvisa : IHotelBookingService
{
    private static readonly CultureInfo EsCo = CultureInfo.GetCultureInfo("es-CO");

    private readonly IHotelBookingService _motor;
    private readonly ITransactionalNotifier? _aviso;
    private readonly ILlaveDeLaReserva _llaves;
    private readonly ReservaSettings _ajustes;
    private readonly ICancellationPolicyEvaluator _politica;
    private readonly IStayContentProvider? _estadias;
    private readonly Func<DateTimeOffset> _ahora;
    private readonly TimeZoneInfo _zona;

    public ReservaDeHotelQueAvisa(
        IHotelBookingService motor,
        ITransactionalNotifier? aviso,
        ILlaveDeLaReserva llaves,
        ReservaSettings ajustes,
        ICancellationPolicyEvaluator politica,
        IStayContentProvider? estadias = null,
        Func<DateTimeOffset>? ahora = null,
        TimeZoneInfo? zonaDelSitio = null)
    {
        _motor = motor ?? throw new ArgumentNullException(nameof(motor));
        _aviso = aviso;
        _llaves = llaves ?? throw new ArgumentNullException(nameof(llaves));
        _ajustes = ajustes ?? throw new ArgumentNullException(nameof(ajustes));
        _politica = politica ?? throw new ArgumentNullException(nameof(politica));
        _estadias = estadias;
        _ahora = ahora ?? (() => DateTimeOffset.UtcNow);
        _zona = zonaDelSitio ?? TimeZoneInfo.Utc;
    }

    public Task<Reservation> HoldAsync(ReservationRequest request, CancellationToken cancellationToken = default)
        => _motor.HoldAsync(request, cancellationToken);

    public Task<Reservation?> GetAsync(string reservationId, CancellationToken cancellationToken = default)
        => _motor.GetAsync(reservationId, cancellationToken);

    public async Task<HotelPaymentResult?> PayAsync(string reservationId, CancellationToken cancellationToken = default)
    {
        var pago = await _motor.PayAsync(reservationId, cancellationToken);
        if (pago is { Outcome: HotelPaymentOutcome.Confirmed })
        {
            var reserva = pago.Reservation;
            var estadia = await EstadiaAsync(reserva, cancellationToken);
            var filas = Filas(reserva, estadia);
            filas["Política"] = _politica.Evaluate(reserva.RatePlanCode, reserva.CheckIn, Hoy()).Description;
            await AvisarAsync(NotificationTypes.HotelReservationConfirmed, reserva, estadia, reserva.TotalPrice, filas, cancellationToken);
        }
        return pago;
    }

    public async Task<HotelCancellationResult?> CancelAsync(
        string reservationId, string? reason, CancellationToken cancellationToken = default)
    {
        // Lo que estaba ANTES: sólo se avisa si esta llamada es la que canceló.
        var antes = await _motor.GetAsync(reservationId, cancellationToken);
        var cancelacion = await _motor.CancelAsync(reservationId, reason, cancellationToken);
        if (cancelacion is not null && antes is { Status: not ReservationStatus.Cancelled }
            && cancelacion.Reservation.Status == ReservationStatus.Cancelled)
        {
            var reserva = cancelacion.Reservation;
            var devolucion = DevolucionDeLaReserva.De(
                reserva.TotalPrice,
                new CancellationOutcome(cancelacion.Refundable, cancelacion.PenaltyAmount, cancelacion.PolicyDescription));
            var estadia = await EstadiaAsync(reserva, cancellationToken);
            var filas = Filas(reserva, estadia);
            filas["Te devolvemos"] = Pesos(devolucion.Devuelto, reserva.Currency)
                + (devolucion.Devuelto > 0m && !string.Equals(cancelacion.RefundStatus, nameof(PaymentStatus.Refunded), StringComparison.Ordinal)
                    ? " (en proceso)"
                    : string.Empty);
            filas["Se retiene"] = Pesos(devolucion.Retenido, reserva.Currency);
            await AvisarAsync(NotificationTypes.HotelReservationCancelled, reserva, estadia, null, filas, cancellationToken);
        }
        return cancelacion;
    }

    /// <summary>La estadía que declara la habitación reservada, o <c>null</c> si no se sabe.</summary>
    private async Task<StayDetail?> EstadiaAsync(Reservation reserva, CancellationToken cancellationToken)
    {
        if (_estadias is null)
        {
            return null;
        }
        try
        {
            return await _estadias.GetStayAsync(reserva.RoomTypeCode, cancellationToken) is { } estadia
                && estadia.RoomTypeCodes.Contains(reserva.RoomTypeCode, StringComparer.OrdinalIgnoreCase)
                    ? estadia
                    : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // La estadía adorna el correo y elige su página; sin ella, el correo sale igual, con la ruta configurada.
            return null;
        }
    }

    private static Dictionary<string, string> Filas(Reservation reserva, StayDetail? estadia)
    {
        var filas = new Dictionary<string, string>(StringComparer.Ordinal);
        if (estadia is not null)
        {
            filas["Estadía"] = estadia.Name;
        }
        filas["Entrada"] = reserva.CheckIn.ToString("d 'de' MMMM 'de' yyyy", EsCo);
        filas["Salida"] = reserva.CheckOut.ToString("d 'de' MMMM 'de' yyyy", EsCo);
        return filas;
    }

    /// <summary>
    /// Adónde lleva el correo (D-006-H3): la página de «Mi reserva» que declara la estadía; sin ella, la página de la
    /// propia estadía; sin página, la ruta configurada. Una reserva hecha desde Viajes no abre «Mi reserva» en el marco de
    /// Hoteles.
    /// </summary>
    private string Enlace(StayDetail? estadia, string llave)
        => _ajustes.EnlaceEn(estadia?.ReservationPageUrl, llave)
            ?? _ajustes.EnlaceEn(estadia?.Url, llave)
            ?? _ajustes.EnlaceCon(llave);

    private Task AvisarAsync(
        string tipo, Reservation reserva, StayDetail? estadia, decimal? monto, IReadOnlyDictionary<string, string> filas,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reserva.GuestEmail))
        {
            return Task.CompletedTask;
        }
        return NotificationEmission.SafeDispatchAsync(_aviso, new NotificationEvent(
            Type: tipo,
            SubjectId: reserva.Id,
            ToEmail: reserva.GuestEmail,
            ToName: reserva.GuestName,
            Code: reserva.Id,
            OccurredAt: _ahora(),
            Amount: monto,
            Currency: reserva.Currency,
            Data: filas,
            ActionPath: Enlace(estadia, _llaves.Firmar(reserva.Id))), cancellationToken);
    }

    private DateOnly Hoy() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_ahora(), _zona).DateTime);

    private static string Pesos(decimal monto, string moneda)
        => string.Equals(moneda, "COP", StringComparison.OrdinalIgnoreCase)
            ? monto.ToString("$ #,##0", EsCo)
            : $"{monto.ToString("#,##0.##", EsCo)} {moneda}";
}
