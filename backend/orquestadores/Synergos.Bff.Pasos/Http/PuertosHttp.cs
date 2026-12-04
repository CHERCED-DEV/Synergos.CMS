using System.Globalization;
using Synergos.Bff.Core;
using Synergos.Core;

namespace Synergos.Bff.Pasos.Http;

/// <summary>
/// Los puertos de los pasos comunes cumplidos por HTTP contra cada capacidad: uno para todos los
/// orquestadores, no un <c>*Ports</c> por cada uno (núcleo N1, P06 del informe 81).
/// </summary>
/// <remarks>
/// <para><b>Dos capas en una clase, y a propósito.</b> Los métodos públicos hablan HTTP y devuelven la
/// forma mínima que leen de la capacidad (<c>…Dto</c>): son los que el gate de compatibilidad
/// (<c>ContratoConsumidorPasosTests</c>) recorre uno a uno contra el contrato comiteado. Los puertos
/// van como implementación EXPLÍCITA y son una línea cada uno sobre el método público: el gate no los
/// ve, y no hace falta, porque no hablan con nadie.</para>
///
/// <para><b>Los nombres de cliente son los de siempre</b> (<c>pricing</c>, <c>inventory</c>,
/// <c>payments</c>, <c>booking</c>, <c>notifications</c>, y desde N2 <c>consent</c>, <c>cart</c>, <c>orders</c> y <c>fulfillment</c>): los registra <c>AddSagaMachinery</c> con su
/// URL, su llave y su timeout por capacidad. Lo compartido con Eventos manda los mismos cuerpos que
/// <c>EventosCapabilities</c>, que sigue siendo el de Eventos (supuesto P5).</para>
/// </remarks>
public sealed class PuertosHttp : CapabilityClients,
    IPricingPort, IOfertaPort, IInventoryPort, IPaymentsPort, INotificationsPort, IBookingPort,
    IConsentPort, ICartPort, IOrdersPort, IFulfillmentPort, IWorkflowPort, IAuditPort, ISigningPort, IDocumentsPort, IAvisosProgramados,
    IDeshacerExistencias, IDeshacerCobros, IDeshacerAgenda, IDeshacerPedidos, IDeshacerPermisos, IDeshacerDocumentos,
    IReservasDeLaAgenda
{
    public const string Pricing = "pricing";
    public const string Inventory = "inventory";
    public const string Payments = "payments";
    public const string Booking = "booking";
    public const string Notifications = CompensationAlert.Capability;
    public const string Consent = "consent";
    public const string Cart = "cart";
    public const string Orders = "orders";
    public const string Fulfillment = "fulfillment";
    public const string Workflow = "workflow";
    public const string Audit = "audit";
    public const string Signing = "signing";
    public const string Documents = "documents";

    /// <summary>Las capacidades con las que habla: las que registra el arranque.</summary>
    public static IReadOnlyList<string> Capacidades { get; } =
        [Pricing, Inventory, Payments, Booking, Notifications, Consent, Cart, Orders, Fulfillment, Workflow, Audit, Signing, Documents];

    public PuertosHttp(IHttpClientFactory clients) : base(clients) { }

    // ── Pricing ─────────────────────────────────────────────────────────────

    /// <summary>Cotiza las líneas; sin código, el cuerpo no lleva <c>promotionCode</c> (como Eventos).</summary>
    public Task<Result<CotizacionDto>> CotizarHttpAsync(
        IReadOnlyList<(Ref Sujeto, int Cantidad)> lineas, string? promocion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(lineas);
        var lines = lineas.Select(l => new { subjectKind = l.Sujeto.Kind, subjectId = l.Sujeto.Id, quantity = l.Cantidad });
        object cuerpo = string.IsNullOrWhiteSpace(promocion) ? new { lines } : new { lines, promotionCode = promocion };
        return Post<CotizacionDto>(Pricing, "v1/quotes", cuerpo, null, ct);
    }

    async Task<Result<QuoteView>> IPricingPort.CotizarAsync(
        IReadOnlyList<(Ref Sujeto, int Cantidad)> lineas, string? promocion, CancellationToken ct)
        => (await CotizarHttpAsync(lineas, promocion, ct)).Map(q => new QuoteView(
            Money.Of(q.Subtotal.Amount, q.Subtotal.Currency),
            q.Discount is { } descuento ? Money.Of(descuento.Amount, descuento.Currency) : Money.Zero(q.Total.Currency),
            Money.Of(q.Tax.Amount, q.Tax.Currency),
            Money.Of(q.Total.Amount, q.Total.Currency),
            q.Lines?.Select(l => (Ref.Create(l.SubjectKind, l.SubjectId), Money.Of(l.UnitPrice.Amount, l.UnitPrice.Currency))).ToList()));

    /// <summary>Fija un precio sin impuesto, vigente hasta <paramref name="hasta"/> (la oferta declarada, P12).</summary>
    public Task<Result<PrecioDto>> FijarPrecioDeLaOfertaAsync(
        Ref sujeto, Money precio, DateTimeOffset? hasta, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sujeto);
        return Post<PrecioDto>(Pricing, "v1/prices", new
        {
            subjectKind = sujeto.Kind,
            subjectId = sujeto.Id,
            amount = new { amount = precio.Amount, currency = precio.Currency },
            taxRateBasisPoints = 0,
            validTo = hasta,
        }, llave, ct);
    }

    async Task<Result<string>> IOfertaPort.FijarPrecioAsync(
        Ref sujeto, Money precio, DateTimeOffset? hasta, IdempotencyKey llave, CancellationToken ct)
        => (await FijarPrecioDeLaOfertaAsync(sujeto, precio, hasta, llave, ct)).Map(p => p.Id);

    /// <summary>El recurso de la agenda de una pieza, con la agenda que tiene (la oferta declarada, NN-22).</summary>
    public Task<Result<RecursoDeLaOfertaDto>> HallarRecursoDeLaOfertaAsync(Ref sujeto, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sujeto);
        return Get<RecursoDeLaOfertaDto>(Booking,
            $"v1/resources/por-sujeto?subjectKind={Uri.EscapeDataString(sujeto.Kind)}&subjectId={Uri.EscapeDataString(sujeto.Id)}", ct);
    }

    /// <summary>Registra el recurso de la agenda de una pieza, con su franja (NB-1).</summary>
    public Task<Result<RecursoDeLaOfertaDto>> RegistrarRecursoDeLaOfertaAsync(
        Ref sujeto, AgendaDeLaPieza agenda, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sujeto);
        ArgumentNullException.ThrowIfNull(agenda);
        return Post<RecursoDeLaOfertaDto>(Booking, "v1/resources", new
        {
            subjectKind = sujeto.Kind,
            subjectId = sujeto.Id,
            capacity = agenda.Cupos,
            timeZoneId = agenda.Zona,
            opening = Apertura(agenda),
            cancellationNoticeMinutes = agenda.AvisoMinutos,
            slotMinutes = agenda.FranjaMinutos,
        }, llave, ct);
    }

    /// <summary>Revisa el recurso ya registrado (NB-7): la agenda entera salvo la zona, que la agenda no cambia.</summary>
    public Task<Result<RevisionDeLaOfertaDto>> RevisarRecursoDeLaOfertaAsync(
        string recurso, AgendaDeLaPieza agenda, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(agenda);
        return Post<RevisionDeLaOfertaDto>(Booking, $"v1/resources/{Uri.EscapeDataString(recurso)}/revise", new
        {
            capacity = agenda.Cupos,
            opening = Apertura(agenda),
            cancellationNoticeMinutes = agenda.AvisoMinutos,
            slotMinutes = agenda.FranjaMinutos,
        }, llave, ct);
    }

    private static List<object> Apertura(AgendaDeLaPieza agenda)
        => agenda.Horario.Select(b => (object)new { day = b.Dia, from = b.Desde, to = b.Hasta }).ToList();

    private static RecursoDeLaPieza DeLaOferta(RecursoDeLaOfertaDto r) => new(r.Id, new AgendaDeLaPieza(
        r.Capacity,
        r.SlotMinutes ?? 0,
        (r.Opening ?? []).Select(a => new BloqueDeAgenda(a.Day ?? "", a.From ?? "", a.To ?? "")).ToList(),
        r.TimeZoneId,
        r.CancellationNoticeMinutes));

    async Task<Result<RecursoDeLaPieza>> IOfertaPort.HallarRecursoAsync(Ref sujeto, CancellationToken ct)
        => (await HallarRecursoDeLaOfertaAsync(sujeto, ct)).Map(DeLaOferta);

    async Task<Result<RecursoDeLaPieza>> IOfertaPort.RegistrarRecursoAsync(Ref sujeto, AgendaDeLaPieza agenda, IdempotencyKey llave, CancellationToken ct)
        => (await RegistrarRecursoDeLaOfertaAsync(sujeto, agenda, llave, ct)).Map(DeLaOferta);

    async Task<Result<(RecursoDeLaPieza Recurso, int Fuera)>> IOfertaPort.RevisarRecursoAsync(
        string recurso, AgendaDeLaPieza agenda, IdempotencyKey llave, CancellationToken ct)
        => (await RevisarRecursoDeLaOfertaAsync(recurso, agenda, llave, ct)).Map(r => (DeLaOferta(r.Resource), (r.Outside ?? []).Count));

    // ── Inventory ───────────────────────────────────────────────────────────

    public Task<Result<ExistenciaDto>> HallarExistenciaAsync(Ref sujeto, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sujeto);
        return Get<ExistenciaDto>(Inventory,
            $"v1/items?subjectKind={Uri.EscapeDataString(sujeto.Kind)}&subjectId={Uri.EscapeDataString(sujeto.Id)}", ct);
    }

    public Task<Result<ApartadoDto>> ApartarExistenciaAsync(
        string itemId, int cantidad, Ref paraQue, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(paraQue);
        return Post<ApartadoDto>(Inventory, $"v1/items/{itemId}/holds",
            new { quantity = cantidad, forKind = paraQue.Kind, forId = paraQue.Id }, llave, ct);
    }

    public Task<Result<ApartadoDto>> ConsumirExistenciaAsync(string holdId, CancellationToken ct)
        => Post<ApartadoDto>(Inventory, $"v1/holds/{holdId}/consume", null, null, ct);

    public Task<Result<ApartadoDto>> SoltarExistenciaAsync(string holdId, CancellationToken ct)
        => Post<ApartadoDto>(Inventory, $"v1/holds/{holdId}/release", null, null, ct);

    public Task<Result<ExistenciaDto>> ReponerExistenciaAsync(string itemId, int cantidad, IdempotencyKey llave, CancellationToken ct)
        => Post<ExistenciaDto>(Inventory, $"v1/items/{itemId}/adjust", new { delta = cantidad }, llave, ct);

    async Task<Result<string>> IInventoryPort.HallarAsync(Ref sujeto, CancellationToken ct)
        => (await HallarExistenciaAsync(sujeto, ct)).Map(i => i.Id);

    async Task<Result<string>> IInventoryPort.ApartarAsync(
        string itemId, int cantidad, Ref paraQue, IdempotencyKey llave, CancellationToken ct)
        => (await ApartarExistenciaAsync(itemId, cantidad, paraQue, llave, ct)).Map(h => h.Id);

    async Task<Result<string>> IInventoryPort.ConsumirAsync(string holdId, CancellationToken ct)
        => (await ConsumirExistenciaAsync(holdId, ct)).Map(h => h.Id);

    async Task<Result<string>> IDeshacerExistencias.SoltarAsync(string apartado, CancellationToken ct)
        => (await SoltarExistenciaAsync(apartado, ct)).Map(h => h.Id);

    async Task<Result<string>> IDeshacerExistencias.ReponerAsync(string pozo, int cantidad, IdempotencyKey llave, CancellationToken ct)
        => (await ReponerExistenciaAsync(pozo, cantidad, llave, ct)).Map(i => i.Id);

    // ── Payments ────────────────────────────────────────────────────────────

    public Task<Result<CobroDto>> AutorizarCobroAsync(Ref paraQue, Ref pagador, Money monto, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(paraQue);
        ArgumentNullException.ThrowIfNull(pagador);
        return Post<CobroDto>(Payments, "v1/payments", new
        {
            forKind = paraQue.Kind,
            forId = paraQue.Id,
            payerKind = pagador.Kind,
            payerId = pagador.Id,
            amount = new { amount = monto.Amount, currency = monto.Currency },
        }, llave, ct);
    }

    public Task<Result<CobroDto>> CapturarCobroAsync(string cobroId, IdempotencyKey llave, CancellationToken ct)
        => Post<CobroDto>(Payments, $"v1/payments/{cobroId}/capture", null, llave, ct);

    public Task<Result<CobroDto>> AnularCobroAsync(string cobroId, CancellationToken ct)
        => Post<CobroDto>(Payments, $"v1/payments/{cobroId}/void", null, null, ct);

    public Task<Result<CobroDto>> LeerCobroAsync(string cobroId, CancellationToken ct)
        => Get<CobroDto>(Payments, $"v1/payments/{cobroId}", ct);

    public Task<Result<CobroDto>> DevolverCobroAsync(string cobroId, Money monto, string motivo, IdempotencyKey llave, CancellationToken ct)
        => Post<CobroDto>(Payments, $"v1/payments/{cobroId}/refund", new
        {
            amount = new { amount = monto.Amount, currency = monto.Currency },
            reason = motivo,
        }, llave, ct);

    async Task<Result<string>> IPaymentsPort.AutorizarAsync(Ref paraQue, Ref pagador, Money monto, IdempotencyKey llave, CancellationToken ct)
        => (await AutorizarCobroAsync(paraQue, pagador, monto, llave, ct)).Map(p => p.Id);

    async Task<Result<string>> IPaymentsPort.CapturarAsync(string cobroId, IdempotencyKey llave, CancellationToken ct)
        => (await CapturarCobroAsync(cobroId, llave, ct)).Map(p => p.Id);

    async Task<Result<string>> IDeshacerCobros.AnularAsync(string cobro, CancellationToken ct)
        => (await AnularCobroAsync(cobro, ct)).Map(p => p.Id);

    async Task<Result<Money>> IDeshacerCobros.DevolvibleAsync(string cobro, CancellationToken ct)
        => (await LeerCobroAsync(cobro, ct)).Map(p => Money.Of(p.Refundable.Amount, p.Refundable.Currency));

    async Task<Result<string>> IDeshacerCobros.DevolverAsync(string cobro, Money monto, string motivo, IdempotencyKey llave, CancellationToken ct)
        => (await DevolverCobroAsync(cobro, monto, motivo, llave, ct)).Map(p => p.Id);

    // ── Booking ─────────────────────────────────────────────────────────────

    public Task<Result<RecursoDto>> HallarRecursoAsync(Ref sujeto, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sujeto);
        return Get<RecursoDto>(Booking,
            $"v1/resources/por-sujeto?subjectKind={Uri.EscapeDataString(sujeto.Kind)}&subjectId={Uri.EscapeDataString(sujeto.Id)}", ct);
    }

    public Task<Result<ApartadoDeAgendaDto>> ApartarVentanaAsync(
        string recurso, TimeWindow ventana, Ref paraQuien, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(paraQuien);
        return Post<ApartadoDeAgendaDto>(Booking, "v1/holds", new
        {
            resourceId = recurso,
            start = ventana.Start,
            end = ventana.End,
            heldForKind = paraQuien.Kind,
            heldForId = paraQuien.Id,
        }, llave, ct);
    }

    /// <summary>Las franjas del recurso en el rango (NB-2): una petición, no una por ventana.</summary>
    public Task<Result<FranjasDto>> FranjasDelRecursoAsync(string recurso, DateTimeOffset desde, DateTimeOffset hasta, CancellationToken ct)
        => Get<FranjasDto>(Booking,
            $"v1/resources/{Uri.EscapeDataString(recurso)}/slots?from={Uri.EscapeDataString(desde.ToString("O", CultureInfo.InvariantCulture))}"
            + $"&to={Uri.EscapeDataString(hasta.ToString("O", CultureInfo.InvariantCulture))}", ct);

    /// <summary>Las reservas de un recurso, por páginas (D-011-R3, la agenda del día del personal).</summary>
    async Task<Result<PaginaDeLaAgenda>> IReservasDeLaAgenda.ReservasDelRecursoAsync(string recurso, int offset, int limite, CancellationToken ct)
        => (await Get<PaginaDeReservasDto>(Booking,
                $"v1/reservations?resourceId={Uri.EscapeDataString(recurso)}&offset={offset.ToString(CultureInfo.InvariantCulture)}"
                + $"&limit={limite.ToString(CultureInfo.InvariantCulture)}", ct))
            .Map(p => new PaginaDeLaAgenda(
                p.Items.Select(r => new ReservaDeLaAgenda(r.Id, r.Start, r.End, r.Status, r.ForKind, r.ForId)).ToList(), p.HasMore));

    public Task<Result<ReservaDto>> ConfirmarApartadoAsync(string apartado, IdempotencyKey llave, CancellationToken ct)
        => Post<ReservaDto>(Booking, $"v1/holds/{apartado}/confirm", null, llave, ct);

    public Task<Result<ApartadoDeAgendaDto>> LiberarApartadoAsync(string apartado, CancellationToken ct)
        => Post<ApartadoDeAgendaDto>(Booking, $"v1/holds/{apartado}/release", null, null, ct);

    public Task<Result<ReservaDto>> CancelarReservaAsync(string reserva, CancellationToken ct)
        => Post<ReservaDto>(Booking, $"v1/reservations/{reserva}/cancel", null, null, ct);

    /// <summary>Cancela con llave: repetir la misma cancelación devuelve lo que hizo la primera (núcleo T052).</summary>
    public Task<Result<ReservaDto>> CancelarReservaConLlaveAsync(string reserva, IdempotencyKey llave, CancellationToken ct)
        => Post<ReservaDto>(Booking, $"v1/reservations/{reserva}/cancel", null, llave, ct);

    async Task<Result<string>> IBookingPort.HallarAsync(Ref sujeto, CancellationToken ct)
        => (await HallarRecursoAsync(sujeto, ct)).Map(r => r.Id);

    async Task<Result<Apartado>> IBookingPort.ApartarAsync(
        string recurso, TimeWindow ventana, Ref paraQuien, IdempotencyKey llave, CancellationToken ct)
        => (await ApartarVentanaAsync(recurso, ventana, paraQuien, llave, ct)).Map(h => new Apartado(h.Id, h.ExpiresAt));

    async Task<Result<IReadOnlyList<FranjaLibre>>> IBookingPort.FranjasAsync(string recurso, DateTimeOffset desde, DateTimeOffset hasta, CancellationToken ct)
        => (await FranjasDelRecursoAsync(recurso, desde, hasta, ct))
            .Map(f => (IReadOnlyList<FranjaLibre>)f.Items.Select(s => new FranjaLibre(s.Start, s.End, s.Free)).ToList());

    async Task<Result<string>> IBookingPort.ConfirmarAsync(string apartado, IdempotencyKey llave, CancellationToken ct)
        => (await ConfirmarApartadoAsync(apartado, llave, ct)).Map(r => r.Id);

    async Task<Result<string>> IDeshacerAgenda.LiberarAsync(string apartado, CancellationToken ct)
        => (await LiberarApartadoAsync(apartado, ct)).Map(h => h.Id);

    async Task<Result<string>> IDeshacerAgenda.CancelarAsync(string reserva, CancellationToken ct)
        => (await CancelarReservaAsync(reserva, ct)).Map(r => r.Id);

    async Task<Result<string>> IDeshacerAgenda.CancelarAsync(string reserva, IdempotencyKey llave, CancellationToken ct)
        => (await CancelarReservaConLlaveAsync(reserva, llave, ct)).Map(r => r.Id);

    // ── Notifications ───────────────────────────────────────────────────────

    /// <summary>Pide un aviso con una plantilla por clave; el texto lo rellena la capacidad.</summary>
    public Task<Result<EntregaDto>> PedirAvisoAsync(
        Ref destinatario, string direccion, string plantilla, IReadOnlyDictionary<string, string> valores,
        IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(destinatario);
        return Post<EntregaDto>(Notifications, "v1/deliveries", new
        {
            toKind = destinatario.Kind,
            toId = destinatario.Id,
            address = direccion,
            templateKey = plantilla,
            values = valores,
        }, llave, ct);
    }

    async Task<Result<string>> INotificationsPort.AvisarAsync(
        Ref destinatario, string direccion, string plantilla, IReadOnlyDictionary<string, string> valores,
        IdempotencyKey llave, CancellationToken ct)
        => (await PedirAvisoAsync(destinatario, direccion, plantilla, valores, llave, ct)).Map(d => d.Id);

    /// <summary>Pide el aviso para que no salga antes de <paramref name="cuando"/> (NN-26 de 003, P13 = A).</summary>
    public Task<Result<EntregaDto>> ProgramarAvisoAsync(
        Ref destinatario, string direccion, string plantilla, IReadOnlyDictionary<string, string> valores, DateTimeOffset cuando,
        IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(destinatario);
        return Post<EntregaDto>(Notifications, "v1/deliveries", new
        {
            toKind = destinatario.Kind,
            toId = destinatario.Id,
            address = direccion,
            templateKey = plantilla,
            values = valores,
            notBeforeUtc = cuando,
        }, llave, ct);
    }

    /// <summary>Retira una entrega que no salió: la capacidad lo anota como abandonada, con el motivo.</summary>
    public Task<Result<EntregaDto>> RetirarAvisoAsync(string entrega, CancellationToken ct)
        => Post<EntregaDto>(Notifications, $"v1/deliveries/{Uri.EscapeDataString(entrega)}/give-up",
            new { reason = "retirado por el flujo que lo programó" }, null, ct);

    async Task<Result<string>> IAvisosProgramados.ProgramarAsync(
        Ref destinatario, string direccion, string plantilla, IReadOnlyDictionary<string, string> valores, DateTimeOffset cuando,
        IdempotencyKey llave, CancellationToken ct)
        => (await ProgramarAvisoAsync(destinatario, direccion, plantilla, valores, cuando, llave, ct)).Map(d => d.Id);

    async Task<Result<string>> IAvisosProgramados.RetirarAsync(string entrega, CancellationToken ct)
    {
        var retirada = await RetirarAvisoAsync(entrega, ct);
        // Ya salió: no hay nada que retirar, y no es un error de quien lo pide.
        return retirada.IsOk || retirada.Rejection!.Code == "notifications.not_retryable"
            ? Result.Ok(entrega)
            : Result.Rejected<string>(retirada.Rejection);
    }

    // ── Consent ─────────────────────────────────────────────────────────────

    /// <summary>
    /// El permiso vigente para un propósito. Por POST y con el sujeto en el cuerpo: sujeto y propósito juntos
    /// son un dato personal y no van en la URL.
    /// </summary>
    public Task<Result<PermisoDto>> VerificarPermisoAsync(Ref sujeto, string proposito, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sujeto);
        return Post<PermisoDto>(Consent, "v1/grants/check",
            new { subjectKind = sujeto.Kind, subjectId = sujeto.Id, purpose = proposito }, null, ct);
    }

    async Task<Result<string>> IConsentPort.VerificarAsync(Ref sujeto, string proposito, CancellationToken ct)
        => (await VerificarPermisoAsync(sujeto, proposito, ct)).Map(p => p.Id);

    /// <summary>
    /// Con qué se afirma la identidad de quien da o retira un permiso por la puerta: la sesión del CMS, que comprobó al
    /// miembro (003-Q8). El token de Identity, cuando se encienda para todos.
    /// </summary>
    public const string AfirmacionDeLaPuerta = nameof(IdentityAssertion.CmsSession);

    /// <summary>Da el permiso, con la versión del texto aceptado (NN-23 de 003).</summary>
    public Task<Result<PermisoDto>> OtorgarPermisoAsync(Ref sujeto, string proposito, string version, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sujeto);
        return Post<PermisoDto>(Consent, "v1/grants", new
        {
            subjectKind = sujeto.Kind,
            subjectId = sujeto.Id,
            purpose = proposito,
            policyVersion = version,
            assertion = AfirmacionDeLaPuerta,
        }, llave, ct);
    }

    /// <summary>Un permiso por su id: de quién es, para qué, y si sigue vigente.</summary>
    public Task<Result<PermisoLeidoDto>> LeerPermisoAsync(string permiso, CancellationToken ct)
        => Get<PermisoLeidoDto>(Consent, $"v1/grants/{Uri.EscapeDataString(permiso)}", ct);

    /// <summary>Retira el permiso del sujeto para el propósito; la capacidad no pide llave: retirar dos veces es lo mismo.</summary>
    public Task<Result<PermisoDto>> RevocarPermisoAsync(Ref sujeto, string proposito, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sujeto);
        return Post<PermisoDto>(Consent, "v1/grants/revoke", new
        {
            subjectKind = sujeto.Kind,
            subjectId = sujeto.Id,
            purpose = proposito,
            assertion = AfirmacionDeLaPuerta,
        }, null, ct);
    }

    async Task<Result<string>> IConsentPort.OtorgarAsync(Ref sujeto, string proposito, string version, IdempotencyKey llave, CancellationToken ct)
        => (await OtorgarPermisoAsync(sujeto, proposito, version, llave, ct)).Map(p => p.Id);

    async Task<Result<string>> IConsentPort.RevocarAsync(Ref sujeto, string proposito, CancellationToken ct)
        => (await RevocarPermisoAsync(sujeto, proposito, ct)).Map(p => p.Id);

    async Task<Result<string>> IDeshacerPermisos.RevocarAsync(string permiso, CancellationToken ct)
    {
        var leido = await LeerPermisoAsync(permiso, ct);
        if (!leido.IsOk) return leido.Rejection!.Code == "consent.grant_not_found" ? Result.Ok(permiso) : Result.Rejected<string>(leido.Rejection);
        if (!leido.Value.Active) return Result.Ok(permiso);

        return (await RevocarPermisoAsync(Ref.Create(leido.Value.SubjectKind, leido.Value.SubjectId), leido.Value.Purpose, ct)).Map(p => p.Id);
    }

    // ── Audit ───────────────────────────────────────────────────────────────

    /// <summary>Anota un asiento en el registro, afirmado con la sesión del CMS (NN-12 de 003).</summary>
    public Task<Result<AsientoDto>> AnotarEnElRegistroAsync(
        Ref actor, string accion, Ref objetivo, IReadOnlyDictionary<string, string> detalles, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(objetivo);
        return Post<AsientoDto>(Audit, "v1/entries", new
        {
            actorKind = actor.Kind,
            actorId = actor.Id,
            action = accion,
            targetKind = objetivo.Kind,
            targetId = objetivo.Id,
            details = detalles,
            assertion = AfirmacionDeLaPuerta,
        }, llave, ct);
    }

    async Task<Result<string>> IAuditPort.AnotarAsync(
        Ref actor, string accion, Ref objetivo, IReadOnlyDictionary<string, string> detalles, IdempotencyKey llave, CancellationToken ct)
        => (await AnotarEnElRegistroAsync(actor, accion, objetivo, detalles, llave, ct)).Map(a => a.Id);

    // ── Signing ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Sella un contenido (NN-24 de 003). A <c>/v1/seals</c> y no a <c>/v1/signatures</c> (#45): aquel token vence y no es
    /// determinista, y una nota o una receta firmada se consulta años después, como el contrato de Alquiler.
    /// </summary>
    public Task<Result<SelloDto>> SellarContenidoAsync(string llave, string contenido, CancellationToken ct)
        => Post<SelloDto>(Signing, "v1/seals", new { purpose = llave, payload = contenido }, null, ct);

    async Task<Result<(string Sello, string LlaveId)>> ISigningPort.SellarAsync(string llave, string contenido, CancellationToken ct)
        => (await SellarContenidoAsync(llave, contenido, ct)).Map(s => (s.Seal, s.KeyId));

    // ── Documents ───────────────────────────────────────────────────────────

    /// <summary>Guarda un documento de un dueño (NN-25 de 003).</summary>
    public Task<Result<DocumentoDto>> GuardarDocumentoAsync(Ref dueno, DocumentoAdjunto documento, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dueno);
        ArgumentNullException.ThrowIfNull(documento);
        return Post<DocumentoDto>(Documents, "v1/documents", new
        {
            ownerKind = dueno.Kind,
            ownerId = dueno.Id,
            name = documento.Nombre,
            contentType = documento.Tipo,
            contentBase64 = documento.ContenidoBase64,
        }, llave, ct);
    }

    /// <summary>Borra un documento: la capacidad lo hace sin llave.</summary>
    public Task<Result<DocumentoDto>> BorrarDocumentoAsync(string documento, CancellationToken ct)
        => Post<DocumentoDto>(Documents, $"v1/documents/{Uri.EscapeDataString(documento)}/delete", null, null, ct);

    async Task<Result<string>> IDocumentsPort.GuardarAsync(Ref dueno, DocumentoAdjunto documento, IdempotencyKey llave, CancellationToken ct)
        => (await GuardarDocumentoAsync(dueno, documento, llave, ct)).Map(d => d.Id);

    async Task<Result<string>> IDeshacerDocumentos.BorrarAsync(string documento, CancellationToken ct)
    {
        var borrado = await BorrarDocumentoAsync(documento, ct);
        return borrado.IsOk || borrado.Rejection!.Code == "documents.document_not_found"
            ? Result.Ok(documento)
            : Result.Rejected<string>(borrado.Rejection);
    }

    // ── Cart ────────────────────────────────────────────────────────────────

    public Task<Result<CanastaDto>> LeerCanastaAsync(string canasta, CancellationToken ct)
        => Get<CanastaDto>(Cart, $"v1/carts/{canasta}", ct);

    public Task<Result<CanastaDto>> CerrarCanastaAsync(string canasta, CancellationToken ct)
        => Post<CanastaDto>(Cart, $"v1/carts/{canasta}/checkout", null, null, ct);

    async Task<Result<CanastaView>> ICartPort.LeerAsync(string canasta, CancellationToken ct)
        => (await LeerCanastaAsync(canasta, ct)).Map(c => new CanastaView(
            Ref.Create(c.OwnerKind, c.OwnerId),
            c.Lines.Select(l => (Ref.Create(l.SubjectKind, l.SubjectId), l.Quantity)).ToList(),
            c.CheckedOut, c.Open));

    async Task<Result<string>> ICartPort.CerrarAsync(string canasta, CancellationToken ct)
        => (await CerrarCanastaAsync(canasta, ct)).Map(c => c.Id);

    // ── Orders ──────────────────────────────────────────────────────────────

    public Task<Result<PedidoDto>> CrearPedidoAsync(
        Ref comprador, IReadOnlyList<LineaDePedido> lineas, Money total, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(comprador);
        ArgumentNullException.ThrowIfNull(lineas);
        return Post<PedidoDto>(Orders, "v1/orders", new
        {
            buyerKind = comprador.Kind,
            buyerId = comprador.Id,
            lines = lineas.Select(l => new
            {
                subjectKind = l.Sujeto.Kind,
                subjectId = l.Sujeto.Id,
                quantity = l.Cantidad,
                unitPrice = new { amount = l.PrecioUnitario.Amount, currency = l.PrecioUnitario.Currency },
            }),
            total = new { amount = total.Amount, currency = total.Currency },
        }, llave, ct);
    }

    public Task<Result<PedidoDto>> CumplirPedidoAsync(string pedido, CancellationToken ct)
        => Post<PedidoDto>(Orders, $"v1/orders/{pedido}/fulfill", null, null, ct);

    public Task<Result<PedidoDto>> CancelarPedidoAsync(string pedido, CancellationToken ct)
        => Post<PedidoDto>(Orders, $"v1/orders/{pedido}/cancel", null, null, ct);

    async Task<Result<string>> IOrdersPort.CrearAsync(
        Ref comprador, IReadOnlyList<LineaDePedido> lineas, Money total, IdempotencyKey llave, CancellationToken ct)
        => (await CrearPedidoAsync(comprador, lineas, total, llave, ct)).Map(o => o.Id);

    async Task<Result<string>> IOrdersPort.CumplirAsync(string pedido, CancellationToken ct)
        => (await CumplirPedidoAsync(pedido, ct)).Map(o => o.Id);

    async Task<Result<string>> IDeshacerPedidos.CancelarAsync(string pedido, CancellationToken ct)
        => (await CancelarPedidoAsync(pedido, ct)).Map(o => o.Id);

    // ── Fulfillment ─────────────────────────────────────────────────────────

    public Task<Result<EnvioDto>> DespacharEnvioAsync(
        Ref paraQue, DireccionDeEnvio direccion, string transportadora, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(paraQue);
        ArgumentNullException.ThrowIfNull(direccion);
        return Post<EnvioDto>(Fulfillment, "v1/shipments", new
        {
            forKind = paraQue.Kind,
            forId = paraQue.Id,
            to = new
            {
                line1 = direccion.Linea1,
                line2 = direccion.Linea2,
                city = direccion.Ciudad,
                region = direccion.Region,
                postalCode = direccion.CodigoPostal,
                country = direccion.Pais,
                contact = direccion.Contacto,
            },
            carrier = transportadora,
        }, llave, ct);
    }

    async Task<Result<string>> IFulfillmentPort.DespacharAsync(
        Ref paraQue, DireccionDeEnvio direccion, string transportadora, IdempotencyKey llave, CancellationToken ct)
        => (await DespacharEnvioAsync(paraQue, direccion, transportadora, llave, ct)).Map(s => s.Id);

    /// <summary>Lleva el envío a otro estado (NS-1 de 013): <c>TrackShipment</c>, sin llave.</summary>
    public Task<Result<EnvioSeguidoDto>> SeguirEnvioAsync(string envio, string estado, string? nota, CancellationToken ct)
        => Post<EnvioSeguidoDto>(Fulfillment, $"v1/shipments/{Uri.EscapeDataString(envio)}/track", new { status = estado, note = nota }, null, ct);

    async Task<Result<string>> IFulfillmentPort.SeguirAsync(string envio, string estado, string? nota, CancellationToken ct)
        => (await SeguirEnvioAsync(envio, estado, nota, ct)).Map(e => e.Status);

    /// <summary>El envío entero (NS-2 de 013): <c>GetShipment</c>.</summary>
    public Task<Result<EnvioCompletoDto>> LeerEnvioAsync(string envio, CancellationToken ct)
        => Get<EnvioCompletoDto>(Fulfillment, $"v1/shipments/{Uri.EscapeDataString(envio)}", ct);

    async Task<Result<EnvioLeido>> IFulfillmentPort.LeerAsync(string envio, CancellationToken ct)
        => (await LeerEnvioAsync(envio, ct)).Map(e => new EnvioLeido(
            e.Id,
            new DireccionDeEnvio(e.To.Line1 ?? string.Empty, e.To.Line2, e.To.City ?? string.Empty, e.To.Region, e.To.PostalCode,
                e.To.Country ?? string.Empty, e.To.Contact),
            e.Carrier, e.TrackingCode, e.Status,
            e.Events.Select(v => new EventoDeEnvio(v.Status, v.Note, v.AtUtc)).ToList()));

    // ── Workflow ────────────────────────────────────────────────────────────

    public Task<Result<InstanciaDto>> ArrancarInstanciaAsync(string proceso, Ref sujeto, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sujeto);
        return Post<InstanciaDto>(Workflow, "v1/instances",
            new { definitionKey = proceso, subjectKind = sujeto.Kind, subjectId = sujeto.Id }, llave, ct);
    }

    /// <summary>Dispara con los roles DECLARADOS en el cuerpo y sin token (009-P6 = A: la guarda es la puerta).</summary>
    public Task<Result<InstanciaDto>> DispararTransicionAsync(
        string instancia, string transicion, Ref actor, IReadOnlyList<string> roles, string? nota, IdempotencyKey llave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return Post<InstanciaDto>(Workflow, $"v1/instances/{Uri.EscapeDataString(instancia)}/fire",
            new { transition = transicion, actorKind = actor.Kind, actorId = actor.Id, actorRoles = roles, note = nota }, llave, ct);
    }

    public Task<Result<InstanciaDto>> LeerInstanciaAsync(string instancia, CancellationToken ct)
        => Get<InstanciaDto>(Workflow, $"v1/instances/{Uri.EscapeDataString(instancia)}", ct);

    async Task<Result<InstanciaDeProceso>> IWorkflowPort.ArrancarAsync(string proceso, Ref sujeto, IdempotencyKey llave, CancellationToken ct)
        => (await ArrancarInstanciaAsync(proceso, sujeto, llave, ct)).Map(Instancia);

    async Task<Result<InstanciaDeProceso>> IWorkflowPort.DispararAsync(
        string instancia, string transicion, Ref actor, IReadOnlyList<string> roles, string? nota, IdempotencyKey llave, CancellationToken ct)
        => (await DispararTransicionAsync(instancia, transicion, actor, roles, nota, llave, ct)).Map(Instancia);

    async Task<Result<InstanciaDeProceso>> IWorkflowPort.LeerAsync(string instancia, CancellationToken ct)
        => (await LeerInstanciaAsync(instancia, ct)).Map(Instancia);

    private static InstanciaDeProceso Instancia(InstanciaDto i)
        => new(i.Id, i.DefinitionKey, i.State,
            i.History.Select(h => new PasoDeLaHistoria(h.Transition, h.From, h.To, Ref.Create(h.ByKind, h.ById), h.Note, h.AtUtc)).ToList());
}

// ── Las formas mínimas que se leen de cada capacidad ────────────────────────
// Sólo los campos que se usan: un DTO que copie la respuesta entera obligaría a tocar esto cada vez
// que una capacidad agrega un campo que no le importa. El gate de compatibilidad cruza cada uno con
// el esquema de la respuesta comiteada.

public sealed record DineroDto(decimal Amount, string Currency);
public sealed record CotizacionDto(
    DineroDto Subtotal, DineroDto Tax, DineroDto Total, DineroDto? Discount = null, IReadOnlyList<LineaCotizadaDto>? Lines = null);
public sealed record LineaCotizadaDto(string SubjectKind, string SubjectId, DineroDto UnitPrice);
public sealed record PrecioDto(string Id, DateTimeOffset? ValidTo);
public sealed record ExistenciaDto(string Id);
public sealed record ApartadoDto(string Id);
public sealed record CobroDto(string Id, DineroDto Refundable);
public sealed record EntregaDto(string Id);
public sealed record RecursoDto(string Id);
public sealed record AperturaDto(string? Day, string? From, string? To);
public sealed record RecursoDeLaOfertaDto(
    string Id, int Capacity, string TimeZoneId, IReadOnlyList<AperturaDto>? Opening, int CancellationNoticeMinutes, int? SlotMinutes);
public sealed record FueraDeLaAgendaDto(string ReservationId);
public sealed record RevisionDeLaOfertaDto(RecursoDeLaOfertaDto Resource, IReadOnlyList<FueraDeLaAgendaDto>? Outside);
public sealed record ApartadoDeAgendaDto(string Id, DateTimeOffset ExpiresAt);
public sealed record FranjaDto(DateTimeOffset Start, DateTimeOffset End, int Free);
public sealed record FranjasDto(IReadOnlyList<FranjaDto> Items);
public sealed record ReservaDto(string Id);

/// <summary>Una reserva de <c>GET v1/reservations</c>, con lo que lee la agenda del día.</summary>
public sealed record ReservaDeAgendaDto(string Id, DateTimeOffset Start, DateTimeOffset End, string Status, string ForKind, string ForId);

/// <summary>Una página de <c>GET v1/reservations</c>.</summary>
public sealed record PaginaDeReservasDto(IReadOnlyList<ReservaDeAgendaDto> Items, bool HasMore);
public sealed record PermisoDto(string Id);
public sealed record AsientoDto(string Id);
public sealed record SelloDto(string Seal, string KeyId);
public sealed record DocumentoDto(string Id);
public sealed record PermisoLeidoDto(string Id, string SubjectKind, string SubjectId, string Purpose, bool Active);
public sealed record LineaDeCanastaDto(string SubjectKind, string SubjectId, int Quantity);
public sealed record CanastaDto(string Id, string OwnerKind, string OwnerId, IReadOnlyList<LineaDeCanastaDto> Lines, bool CheckedOut, bool Open);
public sealed record PedidoDto(string Id);
public sealed record PasoDeHistoriaDto(string Transition, string From, string To, string ByKind, string ById, string? Note, DateTimeOffset AtUtc);
public sealed record InstanciaDto(string Id, string DefinitionKey, string State, IReadOnlyList<PasoDeHistoriaDto> History);
public sealed record EnvioDto(string Id);
public sealed record EnvioSeguidoDto(string Id, string Status);
public sealed record DireccionDto(string? Line1, string? Line2, string? City, string? Region, string? PostalCode, string? Country, string? Contact);
public sealed record EventoDeEnvioDto(string Status, string? Note, DateTimeOffset AtUtc);
public sealed record EnvioCompletoDto(
    string Id, DireccionDto To, string Carrier, string? TrackingCode, string Status, IReadOnlyList<EventoDeEnvioDto> Events);
