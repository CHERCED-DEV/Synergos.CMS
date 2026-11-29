using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Services;
using Synergos.CMS.Web.Services.Catalog;
using Synergos.CMS.Web.Services.Puerta;

namespace Synergos.CMS.Web.Controllers;

/// <summary>
/// API JSON del vertical <strong>Eventos</strong> (OLA 6 — plataforma de eventos
/// enterprise, doc eventos-app-spec). La consumen los módulos Angular
/// <c>eventos-ticketing</c> (cara de asistente) y <c>eventos-manager</c> (cara de
/// organizador). Entrar al dominio = caer directo en la app real: catálogo → ficha →
/// seleccionar (tier/asiento) → pagar → confirmar (e-ticket QR) + dashboard/check-in.
/// </summary>
/// <remarks>
/// La capa Web SOLO orquesta y mapea a DTOs JSON estables — toda la lógica vive en los
/// seams (Application, sin Umbraco — ADR 0002), reusando el MOTOR:
/// <list type="bullet">
/// <item><see cref="IEventCatalogProvider"/> — catálogo + ficha (tiers + seat-map).</item>
/// <item><see cref="IEventTicketingService"/> — checkout (reusa
///   <see cref="IReservationService.HoldItemAsync"/> + <see cref="IPaymentProvider"/>)
///   + confirm (captura + e-tickets QR). Idempotente por orderRef.</item>
/// <item><see cref="IEventManagementService"/> — manage (asistentes/aforo/vendidos)
///   + check-in (idempotente).</item>
/// </list>
/// El precio se formatea es-CO vía <see cref="IPriceFormatter"/>. Contrato (lo programa
/// el agente UI): <c>GET events?q · GET event/{id} · POST checkout · POST confirm ·
/// GET manage/{eventId} · POST checkin</c>.
/// </remarks>
[ApiController]
[Route("api/eventos")]
public sealed class EventosController : ControllerBase
{
    private readonly IEventCatalogProvider _catalog;
    private readonly IEventTicketingService _ticketing;
    private readonly IEventManagementService _management;
    private readonly IPriceFormatter _priceFormatter;
    private readonly IMemberAccessGate _gate;
    private readonly IRealtimeNotifier _realtime;
    private readonly ILogger<EventosController> _logger;

    /// <summary>
    /// El reloj con que se dice si un evento ya pasó y si una localidad está a la venta: el MISMO
    /// instante para la ficha y para el checkout, que lo vuelve a mirar con su propio reloj (#195).
    /// </summary>
    private readonly TimeProvider _reloj;

    /// <summary>Dónde se republica la oferta del catálogo (ADR 0140 F3). Nulo: no hay a dónde.</summary>
    private readonly IEventOfferPublisher? _ofertas;

    /// <summary>El artefacto de las compras hechas por la puerta (ADR 0140 F3). Nulo: no hay puerta.</summary>
    private readonly ArtefactoDeEventos? _artefacto;

    /// <summary>Lo que queda de cada localidad, contado en el libro (D-VERT-2.2b). Null ≡ lo que diga el catálogo.</summary>
    private readonly LoVendidoDelLibro? _vendido;

    /// <summary>
    /// El evento como lo ve quien compra: cada localidad con lo que queda, no con lo que ofrece el catálogo. Sólo para la
    /// ficha y las tarjetas: la oferta que se republica en el orquestador lleva lo del catálogo, porque el orquestador
    /// cuenta sus propias ventas.
    /// </summary>
    private async Task<EventDetail?> ConLoQueQuedaAsync(EventDetail? evento, CancellationToken cancellationToken)
        => evento is null || _vendido is null ? evento : await _vendido.QuedanAsync(evento, cancellationToken);

    public EventosController(
        IEventCatalogProvider catalog,
        IEventTicketingService ticketing,
        IEventManagementService management,
        IPriceFormatter priceFormatter,
        IMemberAccessGate gate,
        IRealtimeNotifier realtime,
        ILogger<EventosController> logger,
        TimeProvider? reloj = null,
        IEventOfferPublisher? ofertas = null,
        ArtefactoDeEventos? artefacto = null,
        LoVendidoDelLibro? vendido = null)
    {
        _vendido = vendido;
        _ofertas = ofertas;
        _artefacto = artefacto;
        _catalog = catalog;
        _ticketing = ticketing;
        _management = management;
        _priceFormatter = priceFormatter;
        _gate = gate;
        _realtime = realtime;
        _logger = logger;
        _reloj = reloj ?? TimeProvider.System;
    }

    // ── T9 — identidad server-trusted (molde de GovController/ShopCatalogController) ──
    //
    // Firmar el QR no sirve de nada si el token se puede pedir: `?holder=<email>` listaba
    // las entradas de CUALQUIERA, y con ellas su token. Cerrar esa fuga es parte de T9,
    // no un extra.

    /// <summary>
    /// Exige un Member autenticado y devuelve su correo <b>server-trusted</b> (el que
    /// indexa las entradas). 401 si es anónimo.
    /// </summary>
    private (IActionResult? denied, string email) RequireMemberEmail()
    {
        var email = _gate.CurrentMemberEmail;
        if (!_gate.IsAuthenticated || string.IsNullOrWhiteSpace(email))
        {
            return (Unauthorized(new { error = "Se requiere iniciar sesión." }), string.Empty);
        }
        return (null, email);
    }

    /// <summary>
    /// Rol(es) que dan acceso a la consola del ORGANIZADOR. <c>organizador</c> es el rol
    /// de dominio (member group), <c>admin</c> entra como superusuario — mismo criterio
    /// que <c>funcionario,admin</c> en Gobierno y <c>doctor,nurse,reception</c> en Healthcare.
    /// </summary>
    private const string OrganizerRolesCsv = "organizador,admin";

    /// <summary>
    /// Exige un ORGANIZADOR para la consola del evento. 401 si es anónimo, 403 si está
    /// autenticado pero sin el rol. Molde de <c>DashboardApiController.Deny</c>.
    /// </summary>
    /// <remarks>
    /// Estas rutas exponen la lista de asistentes con sus datos, mueven el aforo y
    /// publican al catálogo: al revés que comprar una entrada, aquí NO basta con estar
    /// logueado — un asistente cualquiera no es el organizador del evento.
    /// <para><c>StatusCode(403)</c> y NO <c>Forbid()</c>: con auth de members
    /// <c>Forbid()</c> REDIRIGE al login en vez de denegar.</para>
    /// </remarks>
    private IActionResult? RequireOrganizer()
    {
        if (!_gate.IsAuthenticated)
        {
            return Unauthorized(new { error = "Inicie sesión como organizador." });
        }
        if (!_gate.HasAnyRole(OrganizerRolesCsv))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "Su cuenta no tiene permiso de organizador." });
        }
        return null;
    }

    /// <summary>
    /// Publica el check-in en el canal del evento (T7). Best-effort: la entrada YA quedó
    /// validada y persistida, así que un fallo del aviso no puede devolver un error sobre
    /// una operación que sí ocurrió (misma regla que ADR 0037/0106).
    /// </summary>
    private async Task BestEffortPublishAsync(EventCheckInResult result, CancellationToken cancellationToken)
    {
        try
        {
            var channel = RealtimeController.EventosCheckinPrefix + (result.EventId ?? string.Empty);
            var payload = System.Text.Json.JsonSerializer.Serialize(new
            {
                status = result.Status,
                ticketId = result.TicketId,
                attendee = result.AttendeeName,
                // El reloj del controlador, no el del sistema: el mismo de la ficha y de la venta.
                at = _reloj.GetUtcNow(),
            });
            await _realtime.PublishAsync(channel, "checkin", payload, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Realtime: no se pudo avisar del check-in (la entrada SÍ quedó validada).");
        }
    }

    // ── 1. Catálogo / agenda ───────────────────────────────────────────
    // GET /api/eventos/events?q=&category=&city=&sort= → { events:[...] }
    //
    // Los CUATRO parámetros los manda el cliente (`toCatalogQuery`), pero la acción
    // solo declaraba `q`: `category`, `city` y `sort` entraban y se perdían en
    // silencio — un [FromQuery] ausente no falla, devuelve TODO. Resultado: elegir
    // "Más populares" o una ciudad no cambiaba nada, y el cliente NO reordena la
    // respuesta real (su sort/filtro solo corre en el camino mock). Emitir
    // `soldPercent` sin honrar `sort=popular` habría dejado el orden igual de muerto.
    [HttpGet("events")]
    public async Task<IActionResult> Events(
        [FromQuery] string? q,
        [FromQuery] string? category,
        [FromQuery] string? city,
        [FromQuery] string? sort,
        CancellationToken cancellationToken)
    {
        var events = await _catalog.SearchAsync(q, cancellationToken);

        // Facetas: igualdad exacta case-insensitive (misma semántica que el filtro
        // del cliente). Se filtra ANTES de resolver fichas para no pagar detalles
        // que se van a descartar.
        events = ApplyFacet(events, category, static e => e.Category);
        events = ApplyFacet(events, city, static e => e.City);

        // El aforo NO viaja en EventSummary — lo derivan los tiers de la ficha. Sin
        // resolverla aquí, `soldPercent` saldría 0 en la LISTA y el "¡Últimas
        // localidades!" de la tarjeta nunca se pintaría (que es exactamente lo que
        // pasaba). Se resuelve por evento contra la misma seam; un adapter que no
        // quiera pagar N fichas siempre puede cachear detrás de GetEventAsync.
        var dtos = new List<EventSummaryDto>(events.Count);
        foreach (var summary in events)
        {
            var detail = await ConLoQueQuedaAsync(await _catalog.GetEventAsync(summary.Id, cancellationToken), cancellationToken);
            // D-016-Y2: la tarjeta pide la foto a su ancho; la ficha (más abajo) conserva la grande.
            var tarjeta = ToSummaryDto(summary, detail?.SoldPercent ?? 0);
            var foto = ImagenesDeLasApps.Tarjeta(tarjeta.ImageUrl) ?? tarjeta.ImageUrl;
            dtos.Add(tarjeta with { ImageUrl = foto, Cover = foto });
        }

        return Ok(new EventsResponse(SortSummaries(dtos, sort)));
    }

    // Filtro de faceta. Vacío/null = sin filtro (no colapsar el catálogo a cero por
    // un parámetro que el cliente manda vacío).
    private static IReadOnlyList<EventSummary> ApplyFacet(
        IReadOnlyList<EventSummary> events,
        string? value,
        Func<EventSummary, string> selector)
        => string.IsNullOrWhiteSpace(value)
            ? events
            : events.Where(e => string.Equals(selector(e)?.Trim(), value.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList();

    /// <summary>
    /// Ordena el catálogo según el vocabulario que declara la UI
    /// (<c>EventosSortKey</c>: relevance | date-asc | price-asc | price-desc | popular),
    /// documentado allí como "Maps 1:1 to the API `sort` query param".
    /// <c>popular</c> usa <c>soldPercent</c> — por eso se ordena DESPUÉS de resolver
    /// el aforo, no antes. Una clave desconocida (o <c>relevance</c>) conserva el orden
    /// del proveedor, que ya es fecha ascendente: degradar por AUSENCIA, nunca vaciar.
    /// </summary>
    private static IReadOnlyList<EventSummaryDto> SortSummaries(List<EventSummaryDto> dtos, string? sort)
        => (sort ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "date-asc" => dtos.OrderBy(d => d.StartUtc).ToList(),
            "price-asc" => dtos.OrderBy(d => d.PriceFrom).ToList(),
            "price-desc" => dtos.OrderByDescending(d => d.PriceFrom).ToList(),
            "popular" => dtos.OrderByDescending(d => d.SoldPercent).ToList(),
            _ => dtos,
        };

    // ── 2. Ficha de evento ─────────────────────────────────────────────
    // GET /api/eventos/event/{id} → { event, tiers:[...], seatmap }
    [HttpGet("event/{id}")]
    public async Task<IActionResult> Event(string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return BadRequest(new { error = "El id del evento es requerido." });
        }

        var detail = await ConLoQueQuedaAsync(await _catalog.GetEventAsync(id, cancellationToken), cancellationToken);
        if (detail is null)
        {
            return NotFound(new { error = $"Evento '{id}' no encontrado." });
        }

        // UN instante para todas las localidades de la ficha: si cada una mirara el reloj por su
        // cuenta, en el borde de un cierre dos tarjetas podrían contradecirse.
        var ahora = _reloj.GetUtcNow();

        return Ok(new EventDetailResponse(
            // Mismo `soldPercent` que en la lista: la ficha embebe el resumen, y si la
            // clave no saliera también aquí el aviso de aforo moriría en la ficha.
            Event: ToSummaryDto(detail.Summary, detail.SoldPercent),
            Description: detail.Description,
            Highlights: detail.Highlights ?? Array.Empty<string>(),
            Sessions: (detail.Sessions ?? Array.Empty<EventSession>()).Select(ToSessionDto).ToList(),
            Artist: ToArtistDto(detail.Artist),
            Organizer: new EventOrganizerDto(detail.Organizer, string.Empty, string.Empty),
            Tiers: detail.Tiers.Select(t => ToTierDto(t, detail.Summary, ahora)).ToList(),
            SeatMap: ToSeatMapDto(detail.SeatMap),
            Venue: ToVenueDto(detail)));
    }

    // ── 3. Checkout (apartar + abrir sesión de pago) ────────────────────
    // POST /api/eventos/checkout { eventId, items:[{tier,seat?,qty}], attendees:[...] }
    //   → { orderRef, paymentSessionId, amount, currency }
    [HttpPost("checkout")]
    public async Task<IActionResult> Checkout([FromBody] CheckoutRequest? request, CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.EventId))
        {
            return BadRequest(new { error = "eventId es requerido." });
        }

        var items = (request.Items ?? Array.Empty<CheckoutItemRequest>())
            .Select(i => new EventCheckoutItem(i.Tier ?? string.Empty, i.Seat, i.Qty))
            .ToList();
        var attendees = (request.Attendees ?? Array.Empty<AttendeeRequest>())
            .Select(a => new EventAttendeeInfo(a.Name ?? string.Empty, a.Email ?? string.Empty, a.Identification))
            .ToList();

        EventCheckoutResult result;
        try
        {
            var buyer = request.Buyer is not null
                && !string.IsNullOrWhiteSpace(request.Buyer.Name)
                && !string.IsNullOrWhiteSpace(request.Buyer.Email)
                    ? new EventBuyerInfo(request.Buyer.Name.Trim(), request.Buyer.Email.Trim())
                    : null;

            result = await _ticketing.CheckoutAsync(
                request.EventId.Trim(), items, attendees, buyer, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Motivo() });
        }

        return Ok(new CheckoutResponse(
            OrderRef: result.OrderRef,
            PaymentSessionId: result.PaymentSessionId,
            Amount: result.Amount,
            AmountFormatted: _priceFormatter.Format(result.Amount, result.Currency),
            Currency: result.Currency,
            // Contrato UI (CheckoutResult.free): una orden de total cero NO abre sesión de
            // pago. La UI lo deducía del monto; se emite explícito (ADR 0083) para que el
            // contrato sea auto-descriptivo.
            Free: result.Amount <= 0m));
    }

    // ── 4. Confirm (capturar + emitir e-tickets QR) ─────────────────────
    // POST /api/eventos/confirm { orderRef } → { status, tickets:[{id, qr}] }
    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm([FromBody] ConfirmRequest? request, CancellationToken cancellationToken)
    {
        SinCache();
        if (request is null || string.IsNullOrWhiteSpace(request.OrderRef))
        {
            return BadRequest(new { error = "orderRef es requerido." });
        }

        EventConfirmationResult result;
        try
        {
            result = await _ticketing.ConfirmAsync(request.OrderRef.Trim(), cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return NotFound(new { error = ex.Motivo() });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Motivo() });
        }

        var events = await ResolveEventsAsync(result.Tickets, cancellationToken);
        return Ok(new ConfirmResponse(
            Status: result.Status,
            Tickets: result.Tickets.Select(t => ToTicketDto(t, Lookup(events, t))).ToList()));
    }

    // ── 5. Manage (dashboard de organizador) ────────────────────────────
    // GET /api/eventos/manage/{eventId} → { attendees:[...], capacity, sold }   🔒 organizador
    //
    // Devuelve la lista de ASISTENTES con sus datos. Era anónima: cualquiera veía quién
    // va a un evento y cuánto se vendió.
    [HttpGet("manage/{eventId}")]
    public async Task<IActionResult> Manage(string eventId, CancellationToken cancellationToken)
    {
        if (RequireOrganizer() is { } denied) { return denied; }

        if (string.IsNullOrWhiteSpace(eventId))
        {
            return BadRequest(new { error = "eventId es requerido." });
        }

        // Las compras por la puerta que el orquestador ya cerró y nadie volvió a pedir: se confirman
        // acá para que cuenten. Sólo las PENDIENTES de este evento; lo confirmado no toca la red.
        var delEvento = eventId.Trim();
        if (_artefacto is not null)
        {
            await _artefacto.ReconciliarAsync(
                o => string.Equals(o.EventId, delEvento, StringComparison.OrdinalIgnoreCase), cancellationToken);
        }

        EventManageView view;
        try
        {
            view = await _management.GetManageAsync(delEvento, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return NotFound(new { error = ex.Motivo() });
        }

        return Ok(new ManageResponse(
            Attendees: view.Attendees.Select(ToAttendeeDto).ToList(),
            Capacity: view.Capacity,
            Sold: view.Sold));
    }

    // ── 6. Check-in (validar + marcar asistencia, idempotente) ──────────
    // POST /api/eventos/checkin { ticketId } → { status }   🔒 sesión
    //
    // El cuerpo se sigue llamando `ticketId` por compatibilidad de contrato, pero desde
    // T9 lo que se espera es el TOKEN FIRMADO del QR: el id suelto ya no abre la puerta
    // (la UI lo imprime bajo el código, así que valía una foto ajena).
    [HttpPost("checkin")]
    public async Task<IActionResult> CheckIn([FromBody] CheckInRequest? request, CancellationToken cancellationToken)
    {
        // Quemar una entrada es irreversible para su dueño, y quien lo hace es el staff
        // de la puerta: exige ROL de organizador, no solo estar logueado (T9 lo dejó en
        // "cualquier member" para no inventar un rol sin sembrar; ahora ya existe).
        if (RequireOrganizer() is { } denied) { return denied; }

        if (request is null || string.IsNullOrWhiteSpace(request.TicketId))
        {
            return BadRequest(new { error = "ticketId es requerido." });
        }

        var result = await _management.CheckInAsync(request.TicketId.Trim(), cancellationToken);

        // T7 — avisar EN VIVO a la consola: con varias puertas, cada operador ve entrar a
        // la gente sin recargar. Va DESPUÉS de que el check-in ya ocurrió y es
        // best-effort: si nadie escucha o falla el aviso, la entrada sigue validada.
        if (result.Status is "valid" or "already-used")
        {
            await BestEffortPublishAsync(result, cancellationToken);
        }

        // El seam YA sabe de quién es la entrada —el aviso en vivo de arriba lo publica—,
        // pero la respuesta directa devolvía solo el estado: el registro de escaneos de la
        // puerta salía sin nombre, que es justo lo que el operador necesita leer.
        return Ok(new CheckInResponse(result.Status, result.TicketId, result.AttendeeName));
    }

    // ── 7. Mis tickets (cara de asistente) ──────────────────────────────
    // GET /api/eventos/tickets → { tickets:[...] }   🔒 sesión
    //
    // El `?holder=<email>` DESAPARECE: era el IDOR, y además filtraba el token del QR de
    // cualquiera. La bandeja es la del member de la sesión.
    [HttpGet("tickets")]
    public async Task<IActionResult> Tickets(CancellationToken cancellationToken)
    {
        SinCache();
        var (denied, email) = RequireMemberEmail();
        if (denied is not null) { return denied; }

        // Las compras PENDIENTES de quien pide que el orquestador ya cerró: si cerró y no volvió a
        // pedir sus entradas, las ve igual. Lo confirmado no toca la red. Sólo las SUYAS, por su
        // MemberKey —que es el sujeto con que la puerta abrió la compra—, y no por el correo: un correo
        // lo escribe cualquiera en un checkout anónimo, y cada orden ajena con el suyo sería una consulta
        // al orquestador más en cada carga de su lista.
        if (_artefacto is not null && _gate.CurrentMemberKey is { } clave && clave != Guid.Empty)
        {
            var miembro = clave.ToString("n");
            await _artefacto.ReconciliarAsync(o => string.Equals(o.BuyerId, miembro, StringComparison.Ordinal), cancellationToken);
        }

        var tickets = await _ticketing.GetTicketsAsync(email, cancellationToken);
        var events = await ResolveEventsAsync(tickets, cancellationToken);
        return Ok(new TicketsResponse(tickets.Select(t => ToTicketDto(t, Lookup(events, t))).ToList()));
    }

    // ── 8. Transferir ticket (reasigna holder + rota QR + auditado) ─────
    // POST /api/eventos/ticket/{id}/transfer { toEmail } → { ticket, newQr }   🔒 dueño
    [HttpPost("ticket/{id}/transfer")]
    public async Task<IActionResult> TransferTicket(
        string id,
        [FromBody] TransferRequest? request,
        CancellationToken cancellationToken)
    {
        SinCache();
        // Transferir es REGALAR la entrada: sin esta guarda, conocer el id bastaba para
        // quitársela a su dueño (y de paso rotarle el QR, dejándolo fuera del evento).
        var (denied, email) = RequireMemberEmail();
        if (denied is not null) { return denied; }

        if (string.IsNullOrWhiteSpace(id))
        {
            return BadRequest(new { error = "El id del ticket es requerido." });
        }
        var toEmail = request?.Destination;
        if (string.IsNullOrWhiteSpace(toEmail))
        {
            return BadRequest(new { error = "to es requerido." });
        }

        // Ownership: solo se transfiere lo propio. Se comprueba contra la bandeja del
        // member de la sesión, que ya es la lista autorizada.
        var own = await _ticketing.GetTicketsAsync(email, cancellationToken);
        if (!own.Any(t => string.Equals(t.Id, id.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            // 403 y NO Forbid(): con auth de members Forbid REDIRIGE al login.
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "La entrada no es suya." });
        }

        EventTicketTransferResult result;
        try
        {
            result = await _ticketing.TransferTicketAsync(id.Trim(), toEmail.Trim(), cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Motivo() });
        }

        var events = await ResolveEventsAsync(new[] { result.Ticket }, cancellationToken);
        return Ok(new TransferResponse(
            Ticket: ToTicketDto(result.Ticket, Lookup(events, result.Ticket)),
            NewQr: result.NewQr,
            // Contrato UI (TransferResult): la billetera lee `status`, `to` y `ticketId` en
            // la RAÍZ. Sin ellas el cliente rellenaba los tres con lo que él mismo había
            // mandado, o sea daba por transferida una entrada sin mirar la respuesta.
            Status: result.Ticket.Status,
            To: result.Ticket.HolderEmail,
            TicketId: result.Ticket.Id));
    }

    // ── 9. Crear evento (organizador → publica al catálogo) ─────────────
    // POST /api/eventos/event { draft } → { eventId }
    [HttpPost("event")]
    public async Task<IActionResult> CreateEvent([FromBody] EventDraftRequest? request, CancellationToken cancellationToken)
    {
        // Publicar al catálogo era ANÓNIMO: cualquiera colgaba un evento en el sitio.
        if (RequireOrganizer() is { } denied) { return denied; }

        var name = request?.EventName;
        if (string.IsNullOrWhiteSpace(name))
        {
            return BadRequest(new { error = "title es requerido." });
        }

        var tiers = (request!.Tiers ?? Array.Empty<EventTierDraftRequest>())
            .Select(t => new EventTierDraft(t.Name ?? string.Empty, t.UnitPrice, t.Capacity))
            .ToList();

        var draft = new EventDraft(
            Name: name.Trim(),
            Venue: request.Place ?? string.Empty,
            Date: request.StartsAt ?? request.Date ?? default,
            Tiers: tiers,
            SeatMap: null,
            City: request.City,
            Category: request.Category,
            Currency: request.Currency,
            Description: request.Description,
            Organizer: request.Organizer,
            ImageUrl: request.ImageUrl);

        EventCreateResult result;
        try
        {
            result = await _management.CreateEventAsync(draft, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Motivo() });
        }

        // El slug y el estado NO salen de EventCreateResult (solo trae el id), y la UI
        // los lee: sin `id` su normalizador devuelve null y da el POST por caído aunque
        // haya funcionado. Se resuelven contra el catálogo —el evento acaba de
        // publicarse ahí—, con vacío cuando el proveedor no lo devuelve todavía.
        var published = await _catalog.GetEventAsync(result.EventId, cancellationToken);
        return Ok(new CreateEventResponse(
            EventId: result.EventId,
            Id: result.EventId,
            Slug: published?.Summary.Slug ?? string.Empty,
            Status: published is null
                ? string.Empty
                : EventContentRules.BuildStatus(published.Summary.StartUtc, _reloj.GetUtcNow())));
    }

    // ── 11. El artefacto de una compra por la puerta (ADR 0140 F3) ──────
    // POST /api/eventos/compras/{id}/asistentes { attendees:[...] } → { id, asistentes }   🔒 sesión
    // GET  /api/eventos/compras/{id}/entradas → { status, tickets:[...] }                   🔒 sesión
    //
    // La compra la abre y la cierra la PUERTA (/api/flujos/eventos.compra/…); el orquestador no trae
    // entradas ni guarda asistentes. Esto es lo que el CMS agrega: quién se sienta, antes de cerrar, y
    // las entradas con su QR, después. Con el mismo filtro de mismo origen y JSON que la puerta.

    [HttpPost("compras/{id}/asistentes")]
    public async Task<IActionResult> AnotarAsistentes(string id, CancellationToken cancellationToken)
    {
        SinCache();
        if (Miembro() is { } sinSesion) return sinSesion;
        if (FiltroMismoOrigenJson.Origen(Request) is { } ajeno) return Problema(ajeno);
        if (FiltroMismoOrigenJson.Tipo(Request) is { } tipo) return Problema(tipo);
        var (cuerpo, grande) = await FiltroMismoOrigenJson.LeerCuerpoAsync(Request, cancellationToken);
        if (grande is not null) return Problema(grande);
        if (_artefacto is null) return Problema(SinArtefacto);

        AsistentesRequest? pedido;
        try { pedido = JsonSerializer.Deserialize<AsistentesRequest>(cuerpo!, LecturaWeb); }
        catch (JsonException) { pedido = null; }

        var asistentes = (pedido?.Attendees ?? Array.Empty<AttendeeRequest>())
            .Select(a => new EventAttendeeInfo((a.Name ?? string.Empty).Trim(), (a.Email ?? string.Empty).Trim(), a.Identification?.Trim()))
            .ToList();

        var r = await _artefacto.AnotarAsistentesAsync(
            id, _gate.CurrentMemberKey!.Value, _gate.CurrentMemberEmail, _gate.CurrentMemberDisplayName, asistentes, cancellationToken);
        return r.Bien ? Ok(new AsistentesAnotadosResponse(id, r.Anotados)) : Problema(r);
    }

    [HttpGet("compras/{id}/entradas")]
    public async Task<IActionResult> Entradas(string id, CancellationToken cancellationToken)
    {
        SinCache();
        if (Miembro() is { } sinSesion) return sinSesion;
        if (_artefacto is null) return Problema(SinArtefacto);

        var r = await _artefacto.EntradasAsync(
            id, _gate.CurrentMemberKey!.Value, _gate.CurrentMemberEmail, _gate.CurrentMemberDisplayName, cancellationToken);
        if (!r.Bien) return Problema(r);

        var events = await ResolveEventsAsync(r.Entradas!.Tickets, cancellationToken);
        return Ok(new ConfirmResponse(
            Status: r.Entradas.Status,
            Tickets: r.Entradas.Tickets.Select(t => ToTicketDto(t, Lookup(events, t))).ToList()));
    }

    // GET /api/eventos/compras/pendientes?eventId= → { compras:[{ id, status }] }   🔒 sesión
    //
    // Las compras del miembro para ese evento que no tienen acuse —cobradas sin entradas, en curso, sin
    // leer, o deshaciéndose con un cobro por devolver—, para que el elemento no abra OTRA con una llave
    // nueva sin resolverlas antes (ADR 0140, D2, fase D). Sólo las suyas, y sin evento no hay lista: un
    // parámetro mal nombrado no devuelve todo.
    [HttpGet("compras/pendientes")]
    public async Task<IActionResult> ComprasPendientes([FromQuery] string? eventId, CancellationToken cancellationToken)
    {
        SinCache();
        if (Miembro() is { } sinSesion) return sinSesion;
        if (_artefacto is null) return Problema(SinArtefacto);

        var (compras, fallo) = await _artefacto.PendientesAsync(_gate.CurrentMemberKey!.Value, eventId, cancellationToken);
        return fallo is not null
            ? Problema(fallo)
            : Ok(new ComprasPendientesResponse(compras.Select(c => new CompraPendienteDto(c.Id, c.Estado)).ToList()));
    }

    private static readonly JsonSerializerOptions LecturaWeb = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Que nadie guarde la respuesta: lleva el QR firmado —la credencial de entrada al recinto— o los datos
    /// de quien va a sentarse. Lo mismo que la puerta pone en todas las suyas (ADR 0140 F3). También el
    /// rechazo: sale por la misma ruta, y una caché no distingue.
    /// </summary>
    private void SinCache()
    {
        if (HttpContext is { } http) http.Response.Headers.CacheControl = "no-store";
    }

    private static readonly ResultadoDelArtefacto SinArtefacto = new(
        StatusCodes.Status503ServiceUnavailable, "eventos.artefacto_no_disponible", "La compra por la puerta no está abierta en este sitio.");

    /// <summary>El miembro de la sesión con su <c>MemberKey</c>, que es el sujeto de sus compras; si no, 401.</summary>
    private ContentResult? Miembro()
        => _gate.IsAuthenticated && _gate.CurrentMemberKey is { } k && k != Guid.Empty
            ? null
            : Problema(new FalloDeLaPuerta(StatusCodes.Status401Unauthorized, "puerta.sesion_requerida", "Hace falta iniciar sesión."));

    private static ContentResult Problema(FalloDeLaPuerta f) => Problema(f.Estado, f.Codigo, f.Mensaje, f.Transitorio, null);

    private static ContentResult Problema(ResultadoDelArtefacto r)
        => Problema(r.Estado, r.Codigo!, r.Mensaje ?? string.Empty, r.Transitorio, r.EstadoDeLaCompra);

    /// <summary>Un «no» del artefacto como problem+json, con <c>code</c> y <c>transient</c> como la puerta.</summary>
    private static ContentResult Problema(int estado, string codigo, string mensaje, bool transitorio, string? deLaCompra) => new()
    {
        StatusCode = estado,
        ContentType = "application/problem+json",
        Content = JsonSerializer.Serialize(new
        {
            type = "about:blank",
            title = ReasonPhrases.GetReasonPhrase(estado),
            status = estado,
            detail = mensaje,
            code = codigo,
            transient = transitorio,
            // En qué quedó la saga, cuando eso es el motivo: «en curso», «compensada».
            purchaseStatus = deLaCompra,
        }, LecturaWeb),
    };

    // ── 10. Republicar la oferta (administración, a mano) ──────────────
    // POST /api/eventos/oferta/republicar → { total, publicados, fallidos, sinDestino }   🔒 admin
    //
    // Recorre el catálogo activo y publica la oferta de cada evento en el orquestador (ADR 0140 F3).
    // Es la reparación de un publicar que no llegó y la forma de poner a la venta la siembra de la
    // demo, que ningún editor publica. NUNCA corre al arrancar (ADR 0013): lo invoca una persona.
    // Sólo admin, y no el organizador: escribe la oferta de TODOS los eventos, no la de uno.
    [HttpPost("oferta/republicar")]
    public async Task<IActionResult> RepublicarOferta(CancellationToken cancellationToken)
    {
        if (!_gate.IsAuthenticated)
        {
            return Unauthorized(new { error = "Inicie sesión como administrador." });
        }
        if (!_gate.HasAnyRole("admin"))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "Republicar la oferta es de administración." });
        }
        if (_ofertas is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "No hay publicador de la oferta registrado." });
        }

        var resumenes = await _catalog.SearchAsync(null, cancellationToken);
        int publicados = 0, fallidos = 0, sinDestino = 0;
        foreach (var resumen in resumenes)
        {
            var evento = await _catalog.GetEventAsync(resumen.Id, cancellationToken);
            if (evento is null)
            {
                fallidos++;
                _logger.LogWarning("Republicar: el catálogo lista {Evento} y no sirve su ficha.", resumen.Id);
                continue;
            }

            switch (await _ofertas.PublishAsync(evento, cancellationToken))
            {
                case EventOfferOutcome.Published: publicados++; break;
                case EventOfferOutcome.NoDestination: sinDestino++; break;
                default: fallidos++; break;
            }
        }

        return Ok(new RepublicarOfertaResponse(resumenes.Count, publicados, fallidos, sinDestino));
    }

    /// <summary>Cómo terminó republicar: cuántos eventos se recorrieron y qué pasó con cada uno.</summary>
    public sealed record RepublicarOfertaResponse(int Total, int Publicados, int Fallidos, int SinDestino);

    // ── Mappers a DTOs JSON estables ────────────────────────────────────

    /// <summary>
    /// Proyecta el resumen al DTO JSON. <paramref name="soldPercent"/> se pasa aparte
    /// porque el aforo NO vive en <see cref="EventSummary"/>: lo derivan los tiers de la
    /// ficha (<see cref="EventDetail.SoldPercent"/>). Sin fuente, 0 — que la UI lee como
    /// "sin dato de aforo" y simplemente no pinta el aviso de últimas localidades.
    /// </summary>
    private EventSummaryDto ToSummaryDto(EventSummary s, int soldPercent) => new(
        Id: s.Id,
        Slug: s.Slug,
        Title: s.Title,
        Category: s.Category,
        City: s.City,
        Venue: s.Venue,
        VenueName: s.Venue,   // la UI lee `venueName` (mismo recinto que venue)
        StartUtc: s.StartUtc,
        StartsAt: s.StartUtc,   // la UI lee `startsAt` (mismo instante que startUtc)
        ImageUrl: s.ImageUrl,
        Cover: s.ImageUrl,
        PriceFrom: s.PriceFrom,
        FromAmount: s.PriceFrom,   // la UI lee `fromAmount` (número); sin esto todo salía "Gratis"
        PriceFromFormatted: _priceFormatter.Format(s.PriceFrom, s.Currency),
        Currency: s.Currency,
        Mode: s.Mode,
        Geo: s.Geo is null ? null : new EventGeoDto(s.Geo.Lat, s.Geo.Lng),
        Subtitle: EventContentRules.BuildSubtitle(s.Venue, s.City),
        Status: EventContentRules.BuildStatus(s.StartUtc, _reloj.GetUtcNow()),
        Badges: EventContentRules.BuildBadges(s.Mode),
        SoldPercent: soldPercent);

    // Artista: null-safe. Si el evento no lo provee, cadena vacía → el normalizador
    // cliente cae a event.title (contrato UI: artist.name || event.title).
    private static EventArtistDto ToArtistDto(EventArtist? a) =>
        a is null
            ? new EventArtistDto(string.Empty, string.Empty, 0)
            : new EventArtistDto(a.Name, a.Headline, a.Followers, string.IsNullOrWhiteSpace(a.Role) ? null : a.Role.Trim());

    private static EventSessionDto ToSessionDto(EventSession s) =>
        new(s.Id, s.Time, s.Title, s.Speaker);

    private EventTierDto ToTierDto(EventTier t, EventSummary evento, DateTimeOffset ahora) => new(
        Id: t.Code,   // la UI lee `tier.id` para el checkout (mismo valor que code)
        Code: t.Code,
        Name: t.Name,
        Amount: t.Price,   // la UI lee `tier.amount` (major units) para el precio
        Price: t.Price,
        PriceFormatted: _priceFormatter.Format(t.Price, t.Currency),
        Currency: t.Currency,
        Capacity: t.Capacity,
        Remaining: t.Remaining,
        MaxPerOrder: t.MaxPerOrder,
        ZoneId: t.ZoneId,
        // Cara editorial de la tarjeta de tier. Se emite SIEMPRE la clave, con el
        // vacío colapsado (ADR 0083): el contrato JSON tiene que ser auto-descriptivo,
        // no depender de que el normalizador cliente adivine la ausencia.
        Description: t.Description ?? string.Empty,
        Perks: t.Perks ?? Array.Empty<string>(),
        SaleWindow: t.SaleWindow ?? string.Empty,
        Featured: t.Featured,
        // #195 — la ventana que CIERRA la venta, para que la tarjeta pinte «Venta cerrada» o «Aún
        // no está a la venta» sin leer el texto. `onSale` es la MISMA regla que aplica el checkout
        // (CalendarioDeVenta): si la ficha y el cobro la calcularan distinto, la tarjeta diría «a la
        // venta» sobre lo que el checkout rechaza.
        SaleOpensAt: t.SaleOpensUtc,
        SaleClosesAt: t.SaleClosesUtc,
        OnSale: CalendarioDeVenta.PorQueNoSeVende(evento, ahora) is null
            && CalendarioDeVenta.PorQueNoSeVende(t, ahora) is null);

    private EventSeatMapDto? ToSeatMapDto(EventSeatMap? map)
    {
        if (map is null)
        {
            return null;
        }
        return new EventSeatMapDto(
            VenueName: map.VenueName,
            Zones: map.Zones.Select(z => new EventZoneDto(
                Id: z.Id,
                Name: z.Name,
                Price: z.Price,
                PriceFormatted: _priceFormatter.Format(z.Price, z.Currency),
                Currency: z.Currency,
                TierCode: z.TierCode,
                Rows: z.Rows.Select(r => new EventRowDto(
                    Label: r.Label,
                    Seats: r.Seats.Select(seat => new EventSeatDto(seat.Id, seat.Label, seat.Status)).ToList()))
                    .ToList()))
                .ToList());
    }

    // Proyecta el venue con la forma anidada que lee la ficha v2 (EventVenue →
    // VenueZone → SeatMapPayload): venue.zones[].seatmap.rows[].seats[]. Reusa el
    // seat-map del dominio.
    //
    // Devolvía null en cuanto SeatMap era null, o sea en TODO evento modo general — y
    // como 3 de los 4 del catálogo lo son, la ficha se quedaba sin recinto en la
    // mayoría de casos. Pero un recinto EXISTE aunque sus asientos no estén numerados:
    // el nombre y la ciudad ya viven en el summary. Modo general → mismo venue, con
    // `zones` vacío (que es justo lo que la UI lee para decidir si hay seat-map).
    //
    // La dirección de calle no existe en el dominio → cadena vacía en ambos modos. No
    // se inventa: el contrato manda emitir la clave, no rellenarla.
    // `type` del asiento = tier de la zona (price-level).
    private static EventVenueDto ToVenueDto(EventDetail detail)
    {
        var geo = detail.Summary.Geo is null
            ? null
            : new EventGeoDto(detail.Summary.Geo.Lat, detail.Summary.Geo.Lng);

        var map = detail.SeatMap;
        if (map is null)
        {
            return new EventVenueDto(
                Name: detail.Summary.Venue ?? string.Empty,
                Address: string.Empty,
                City: detail.Summary.City ?? string.Empty,
                Zones: Array.Empty<EventVenueZoneDto>(),
                Geo: geo);
        }

        return new EventVenueDto(
            Name: map.VenueName,
            Address: string.Empty,
            City: detail.Summary.City ?? string.Empty,
            Geo: geo,
            Zones: map.Zones.Select(z => new EventVenueZoneDto(
                Id: z.Id,
                Name: z.Name,
                Amount: z.Price,
                Seatmap: new EventVenueSeatmapDto(
                    Rows: z.Rows.Select(r => new EventVenueRowDto(
                        RowNumber: r.Label,
                        Seats: r.Seats.Select(seat => new EventVenueSeatDto(
                            Id: seat.Id,
                            Type: z.TierCode,
                            Available: !string.Equals(seat.Status, "sold", StringComparison.OrdinalIgnoreCase),
                            Price: z.Price)).ToList())).ToList())))
                .ToList());
    }

    /// <summary>
    /// Proyecta la entrada al DTO JSON. <paramref name="ev"/> es el resumen del evento al
    /// que pertenece, cuando se pudo resolver: la entrada guarda el <c>eventId</c> y nada
    /// más, así que el título, el recinto y la fecha —que la billetera pinta en cada
    /// tarjeta— salen del catálogo. Null (evento retirado del catálogo) emite las tres
    /// claves vacías; no se inventan.
    /// </summary>
    private static EventTicketDto ToTicketDto(EventTicket t, EventSummary? ev = null) => new(
        Id: t.Id,
        Qr: t.Qr,
        EventId: t.EventId,
        AttendeeName: t.AttendeeName,
        Attendee: t.AttendeeName,
        Tier: t.Tier,
        Seat: t.Seat,
        HolderEmail: t.HolderEmail,
        Holder: t.HolderEmail,
        Status: t.Status,
        EventTitle: ev?.Title ?? string.Empty,
        VenueName: ev?.Venue ?? string.Empty,
        StartsAt: ev is null ? string.Empty : ev.StartUtc.ToString("o", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// Resuelve los resúmenes de los eventos de un lote de entradas, UNA vez por evento
    /// distinto. Un evento que el catálogo ya no tiene queda fuera del mapa y sus entradas
    /// se emiten sin título/recinto/fecha — la entrada sigue siendo válida.
    /// </summary>
    private async Task<Dictionary<string, EventSummary>> ResolveEventsAsync(
        IEnumerable<EventTicket> tickets,
        CancellationToken cancellationToken)
    {
        var byId = new Dictionary<string, EventSummary>(StringComparer.OrdinalIgnoreCase);
        foreach (var eventId in tickets.Select(t => t.EventId)
                     .Where(id => !string.IsNullOrWhiteSpace(id))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var detail = await _catalog.GetEventAsync(eventId, cancellationToken);
            if (detail is not null)
            {
                byId[eventId] = detail.Summary;
            }
        }
        return byId;
    }

    private static EventSummary? Lookup(IReadOnlyDictionary<string, EventSummary> events, EventTicket t)
        => t.EventId is not null && events.TryGetValue(t.EventId, out var ev) ? ev : null;

    private static EventAttendeeDto ToAttendeeDto(EventAttendee a) => new(
        TicketId: a.TicketId,
        Name: a.Name,
        Email: a.Email,
        Tier: a.Tier,
        Seat: a.Seat,
        CheckedIn: a.CheckedIn,
        // Contrato UI (ManagedAttendee.state): "checked-in" | "pending". La UI NO lee
        // `checkedIn`, así que la tabla de asistentes daba a TODOS por pendientes —
        // incluidos los que ya habían entrado por la puerta.
        State: a.CheckedIn ? "checked-in" : "pending");

    // ── Request DTOs (binding del módulo Angular) ───────────────────────

    public sealed record CheckoutItemRequest(string? Tier, string? Seat, int Qty);

    /// <summary>
    /// Un asistente del checkout. La UI (<c>Attendee</c>) manda <c>document</c>;
    /// <c>documentId</c> se conserva para consumers previos y gana el primero que venga.
    /// Es el documento que se pide en la puerta de un evento con entrada nominada: se
    /// descartaba en silencio.
    /// </summary>
    public sealed record AttendeeRequest(string? Name, string? Email, string? DocumentId = null, string? Document = null)
    {
        public string? Identification => string.IsNullOrWhiteSpace(Document) ? DocumentId : Document;
    }

    /// <summary>Quien compra, que no tiene por qué ir al evento.</summary>
    public sealed record BuyerRequest(string? Name, string? Email);

    /// <summary><c>POST /compras/{id}/asistentes</c>: quién va a sentarse, uno por entrada apartada.</summary>
    public sealed record AsistentesRequest(IReadOnlyList<AttendeeRequest>? Attendees);

    /// <summary>Cuántos asistentes quedaron anotados en la compra.</summary>
    public sealed record AsistentesAnotadosResponse(string Id, int Asistentes);

    /// <summary>Una compra del miembro sin acuse: su id (la referencia) y en qué quedó.</summary>
    public sealed record CompraPendienteDto(string Id, string Status);

    /// <summary><c>GET /compras/pendientes?eventId=</c>: las compras sin acuse del miembro para ese evento.</summary>
    public sealed record ComprasPendientesResponse(IReadOnlyList<CompraPendienteDto> Compras);

    /// <summary>
    /// <c>POST /checkout</c> — evento + ítems + asistentes + quien compra.
    /// </summary>
    /// <remarks>
    /// <b><c>Buyer</c> faltaba y se descartaba en silencio</b> (#107). La app lo manda desde
    /// siempre; el motor asumía que el comprador era <c>attendees[0]</c>, así que quien compra
    /// cuatro entradas para su familia y se queda en casa no recibía su propia confirmación —
    /// le llegaba al primero de la lista.
    /// </remarks>
    public sealed record CheckoutRequest(
        string? EventId,
        IReadOnlyList<CheckoutItemRequest>? Items,
        IReadOnlyList<AttendeeRequest>? Attendees,
        BuyerRequest? Buyer = null);

    public sealed record ConfirmRequest(string? OrderRef);

    public sealed record CheckInRequest(string? TicketId);

    // ── Response DTOs (JSON estable para la UI) ─────────────────────────

    public sealed record EventGeoDto(double Lat, double Lng);

    public sealed record EventSummaryDto(
        string Id,
        string Slug,
        string Title,
        string Category,
        string City,
        string Venue,
        // Contrato (EventSummary.venueName): la UI lee `venueName` y solo cae a `venue`
        // por el `??` defensivo de su normalizador. Ambos portan el mismo recinto.
        string VenueName,
        DateTimeOffset StartUtc,
        // Contrato (EventSummary.startsAt): la UI lee `startsAt` (ISO) para la fecha
        // en cards/ficha/wallet. `startUtc` se conserva para consumers previos; ambos
        // portan el mismo instante.
        DateTimeOffset StartsAt,
        string ImageUrl,
        string Cover,
        decimal PriceFrom,
        decimal FromAmount,
        string PriceFromFormatted,
        string Currency,
        string Mode,
        // Contrato: la clave es "geo" (lat/lng del venue para el mapa/discovery),
        // null si el evento no tiene ubicación geocodificada.
        [property: JsonPropertyName("geo")] EventGeoDto? Geo,
        // Contrato UI (EventSummary): subtítulo compuesto (venue · ciudad), estado de
        // ciclo de vida derivado de la fecha, y chips freeform derivados del modo.
        string Subtitle,
        string Status,
        IReadOnlyList<string> Badges,
        // Contrato UI (EventSummary.soldPercent): 0..100 del aforo vendido. La tarjeta
        // pinta "¡Últimas localidades!" con >= 80 y el catálogo ordena por popularidad
        // con esta clave. Viene de EventDetail.SoldPercent (derivado de los tiers), NO
        // de EventSummary: el aforo vive en la ficha, no en el resumen.
        int SoldPercent);

    public sealed record EventsResponse(IReadOnlyList<EventSummaryDto> Events);

    public sealed record EventTierDto(
        // Contrato: la UI lee `id` (el checkout manda tier.id). `code` se conserva
        // para consumers previos; ambos portan el código del tier.
        string Id,
        string Code,
        string Name,
        // La UI (TicketTier) lee `amount` (major units) — `tierPriceLabel` hace
        // formatPrice(tier.amount). Se emite explícito (ADR 0083) en vez de depender
        // del fallback `amount ?? price` del normalizador cliente. `price`/`priceFormatted`
        // se conservan para consumers previos; todos portan el mismo valor.
        decimal Amount,
        decimal Price,
        string PriceFormatted,
        string Currency,
        int Capacity,
        int Remaining,
        int MaxPerOrder,
        string? ZoneId,
        // Contrato UI (TicketTier): la tarjeta de tier lee `description` (qué incluye),
        // `perks` (viñetas de inclusiones), `saleWindow` (cierre de venta YA formateado
        // en es-CO) y `featured` (resalta el tier recomendado). Sin estos cuatro la
        // tarjeta solo mostraba precio y aforo.
        string Description,
        IReadOnlyList<string> Perks,
        string SaleWindow,
        bool Featured,
        // #195 — la ventana de venta legible por máquina: instantes ISO 8601 con su desfase
        // («2026-08-15T00:00:00-05:00»). La apertura incluye su instante; el CIERRE no —es el
        // primer instante en que ya no se vende—. Sin ventana, la clave NO sale (no `null`): no hay
        // nada que pintar, y un `null` invitaría a leerlo como «cerrada».
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? SaleOpensAt,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? SaleClosesAt,
        // Si se vende AHORA, según el reloj del servidor: el evento no ha empezado y la localidad
        // está dentro de su ventana. El aforo va aparte (`remaining`): una localidad agotada puede
        // estar a la venta y sin cupo, que la tarjeta pinta distinto.
        bool OnSale);

    public sealed record EventSeatDto(string Id, string Label, string Status);

    public sealed record EventRowDto(string Label, IReadOnlyList<EventSeatDto> Seats);

    public sealed record EventZoneDto(
        string Id,
        string Name,
        decimal Price,
        string PriceFormatted,
        string Currency,
        string TierCode,
        IReadOnlyList<EventRowDto> Rows);

    public sealed record EventSeatMapDto(string VenueName, IReadOnlyList<EventZoneDto> Zones);

    // Contrato UI (EventOrganizer): la ficha lee organizer.name (objeto).
    public sealed record EventOrganizerDto(string Name, string Headline, string Avatar);

    // Contrato UI (EventArtist): la ficha lee artist.{name,headline,followers,role}.
    public sealed record EventArtistDto(string Name, string Headline, int Followers, string? Role = null);

    // Contrato UI (EventSession): la agenda lee session.{id,time,title,speaker}.
    public sealed record EventSessionDto(string Id, string Time, string Title, string Speaker);

    // ── Venue anidado (contrato UI EventVenue → VenueZone → SeatMapPayload) ──────
    // Es la forma que consume <synergos-seat-map>; distinta del EventSeatMapDto plano
    // de arriba (que se conserva por compat). rowNumber/available/type calcan las
    // claves exactas que lee la UI v2.

    public sealed record EventVenueSeatDto(
        string Id,
        // `type` (opcional en SeatMapSeat): se puebla con el tier de la zona
        // (price-level), útil para colorear el asiento por tier en el seat-map.
        string Type,
        bool Available,
        decimal Price);

    public sealed record EventVenueRowDto(
        // Contrato: la UI lee `rowNumber` (number|string); acá el label de la fila.
        [property: JsonPropertyName("rowNumber")] string RowNumber,
        IReadOnlyList<EventVenueSeatDto> Seats);

    public sealed record EventVenueSeatmapDto(IReadOnlyList<EventVenueRowDto> Rows);

    public sealed record EventVenueZoneDto(
        string Id,
        string Name,
        decimal Amount,
        // Contrato: la clave es "seatmap" (payload para <synergos-seat-map>).
        [property: JsonPropertyName("seatmap")] EventVenueSeatmapDto Seatmap);

    public sealed record EventVenueDto(
        string Name,
        string Address,
        string City,
        IReadOnlyList<EventVenueZoneDto> Zones,
        // Coordenada del recinto (la misma del summary), para el mapa de la ficha.
        // null si el evento no está geocodificado.
        [property: JsonPropertyName("geo")] EventGeoDto? Geo);

    public sealed record EventDetailResponse(
        EventSummaryDto Event,
        string Description,
        // Contrato UI: la ficha lee `highlights` (string[], bullets "por qué asistir")
        // y `sessions` (agenda). Vacíos ocultan la sección (el template hace .length>0).
        IReadOnlyList<string> Highlights,
        IReadOnlyList<EventSessionDto> Sessions,
        // Contrato UI: la ficha lee `artist.{name,headline,followers}` (perfil del acto).
        EventArtistDto Artist,
        // Contrato: la UI lee `organizer.name` (objeto {name,headline,avatar}), no un
        // string. headline/avatar no tienen fuente en EventDetail → cadena vacía.
        EventOrganizerDto Organizer,
        IReadOnlyList<EventTierDto> Tiers,
        // Contrato exacto: la clave es "seatmap" (todo minúscula), null en eventos
        // modo general. El default camelCase daría "seatMap"; lo fijamos al contrato.
        // Se conserva para consumers previos; la ficha v2 lee la forma anidada `venue`.
        [property: JsonPropertyName("seatmap")] EventSeatMapDto? SeatMap,
        // Contrato UI (EventVenue): la ficha lee `venue.{name,address,city}` SIEMPRE y
        // `venue.zones[]` con la forma anidada
        // {id,name,amount,seatmap:{rows:[{rowNumber,seats:[{id,type,available,price}]}]}}.
        // En modo general el recinto SÍ va (nombre + ciudad) y `zones` sale vacío: lo que
        // falta son los asientos numerados, no el lugar.
        [property: JsonPropertyName("venue")] EventVenueDto Venue);

    public sealed record CheckoutResponse(
        string OrderRef,
        string PaymentSessionId,
        decimal Amount,
        string AmountFormatted,
        string Currency,
        bool Free);

    public sealed record EventTicketDto(
        string Id,
        string Qr,
        string EventId,
        string AttendeeName,
        // Contrato UI (ETicket.attendee + WalletTicket.holder): la confirmación lee
        // `attendee` y la billetera `holder`. `attendeeName`/`holderEmail` se conservan
        // para consumers previos; cada par porta el mismo valor.
        string Attendee,
        string Tier,
        string? Seat,
        string HolderEmail,
        string Holder,
        string Status,
        // Contrato UI (WalletTicket): la tarjeta de "mis entradas" lee `eventTitle`,
        // `venueName` y `startsAt`. NO viven en EventTicket —solo su `eventId`—, así que
        // se resuelven contra el catálogo en el mapper. Sin ellas la billetera pintaba
        // "Evento", sin recinto y sin fecha, en TODAS las entradas.
        string EventTitle,
        string VenueName,
        // ISO del inicio del evento. Cadena vacía —y no una fecha inventada— cuando el
        // evento ya no está en el catálogo: la tarjeta oculta la línea.
        string StartsAt);

    public sealed record ConfirmResponse(string Status, IReadOnlyList<EventTicketDto> Tickets);

    // ── OLA 3 — Mis tickets / transferir / crear evento ─────────────────

    public sealed record TicketsResponse(IReadOnlyList<EventTicketDto> Tickets);

    /// <summary>
    /// El destinatario de la transferencia. La UI manda <c>{ to }</c>; <c>toEmail</c> se
    /// conserva para consumers previos y gana el primero que venga.
    /// </summary>
    /// <remarks>
    /// <b>Los DOS son nulables a propósito</b>, y no es cosmético: con <c>[ApiController]</c>
    /// y tipos de referencia no anulables, un <c>string</c> obligatorio hace que la
    /// validación automática rechace con 400 cualquier cuerpo que no lo traiga — y el
    /// cliente real manda <c>to</c>, no <c>toEmail</c>. Es la lección que ya costó los
    /// favoritos de Propiedades (<see cref="RealtyController.FavoriteRequest"/>).
    /// </remarks>
    public sealed record TransferRequest(string? ToEmail = null, string? To = null)
    {
        /// <summary>El correo destino, venga por la clave que venga.</summary>
        public string? Destination => string.IsNullOrWhiteSpace(To) ? ToEmail : To;
    }

    public sealed record TransferResponse(
        EventTicketDto Ticket,
        // Contrato exacto: la clave es "newQr" — el nuevo payload QR emitido tras
        // la transferencia (el QR viejo queda invalidado).
        [property: JsonPropertyName("newQr")] string NewQr,
        // Contrato UI (TransferResult): status | to | ticketId, en la raíz.
        string Status,
        string To,
        string TicketId);

    /// <summary>
    /// Una localidad del borrador. La UI (<c>CreateTierDraft</c>) manda <c>amount</c>;
    /// <c>price</c> se conserva para consumers previos.
    /// </summary>
    public sealed record EventTierDraftRequest(string? Name, decimal Price = 0m, int Capacity = 0, decimal? Amount = null)
    {
        /// <summary>El precio de la localidad, venga por la clave que venga.</summary>
        public decimal UnitPrice => Amount ?? Price;
    }

    /// <summary>
    /// El borrador del wizard SH-6. Las claves que la UI manda de verdad
    /// (<c>CreateEventRequest</c>) son <c>title</c>, <c>venueName</c> y <c>startsAt</c>;
    /// <c>name</c>/<c>venue</c>/<c>date</c> se conservan para consumers previos.
    /// </summary>
    /// <remarks>
    /// <b>TODO nulable, y ahí estaba el defecto.</b> <c>Name</c> era un <c>string</c> no
    /// anulable, así que con <c>[ApiController]</c> la validación automática rechazaba con
    /// 400 el cuerpo del wizard —que manda <c>title</c>— ANTES de entrar al método. Publicar
    /// un evento fallaba el 100 % de las veces y no se notaba porque el cliente lo tapa con
    /// un id inventado y un "borrador creado".
    /// <para><c>mode</c> y <c>capacity</c> los manda la UI y NO tienen sitio en
    /// <see cref="EventDraft"/>: el modo lo RESUELVE <c>EventContentRules.ResolveMode</c> a
    /// partir de si hay mapa servible, y el aforo es la suma de las localidades. No se
    /// aceptan para no fingir que se guardan.</para>
    /// </remarks>
    public sealed record EventDraftRequest(
        string? Name = null,
        string? Title = null,
        string? Venue = null,
        string? VenueName = null,
        DateTimeOffset? Date = null,
        DateTimeOffset? StartsAt = null,
        IReadOnlyList<EventTierDraftRequest>? Tiers = null,
        string? City = null,
        string? Category = null,
        string? Currency = null,
        string? Description = null,
        string? Organizer = null,
        string? ImageUrl = null)
    {
        /// <summary>El nombre del evento, venga por la clave que venga.</summary>
        public string? EventName => string.IsNullOrWhiteSpace(Title) ? Name : Title;

        /// <summary>El recinto, venga por la clave que venga.</summary>
        public string? Place => string.IsNullOrWhiteSpace(VenueName) ? Venue : VenueName;
    }

    // Contrato UI (CreateEventResult): id | slug | status. `eventId` se conserva para
    // consumers previos y porta el mismo id.
    public sealed record CreateEventResponse(string EventId, string Id, string Slug, string Status);

    public sealed record EventAttendeeDto(
        string TicketId,
        string Name,
        string Email,
        string Tier,
        string? Seat,
        bool CheckedIn,
        string State);

    public sealed record ManageResponse(
        IReadOnlyList<EventAttendeeDto> Attendees,
        int Capacity,
        int Sold);

    // Contrato UI (CheckInResult): status | ticketId? | attendee?. Null en `invalid`
    // (no hay entrada de la que hablar) — no se inventa un nombre.
    public sealed record CheckInResponse(string Status, string? TicketId, string? Attendee);
}
