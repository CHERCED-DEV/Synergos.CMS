using Microsoft.AspNetCore.Mvc;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Web.Controllers;

/// <summary>
/// API JSON del MOTOR transaccional multi-producto (dominio Booking — doc
/// booking-app-spec). Es el arquetipo del flujo unificado seleccionar → pagar
/// (una sola vez) → confirmar para un CARRITO DE VIAJE con ítems heterogéneos
/// (hotel + vuelo + auto). Delega a los 3 providers de búsqueda
/// (<see cref="IRoomAvailabilityProvider"/>, <see cref="IFlightAvailabilityProvider"/>,
/// <see cref="ICarRentalProvider"/>) y orquesta el checkout/confirm vía
/// <see cref="ITravelCartService"/>, formateando precios es-CO con
/// <see cref="IPriceFormatter"/>.
/// </summary>
/// <remarks>
/// Coexiste con <c>BookingController</c> (api/booking, flujo hotel de un solo
/// producto) sin duplicarlo ni tocarlo: este controller es el caso GENERAL
/// (N ítems, un pago), aquél es el caso N=1 del vertical Hoteles. La capa Web
/// SOLO orquesta y mapea a DTOs JSON estables — toda la lógica vive en los seams
/// (Application, sin Umbraco — ADR 0002). Los seams se cambian por adapters
/// reales sin tocar este controller. API pública (sin auth-gate): el orderRef es
/// la credencial para confirm.
/// </remarks>
[ApiController]
[Route("api/travel")]
public sealed class TravelController : ControllerBase
{
    private readonly IRoomAvailabilityProvider _hotels;
    private readonly IFlightAvailabilityProvider _flights;
    private readonly ICarRentalProvider _cars;
    private readonly ITravelCartService _cart;
    private readonly IStayContentProvider _stays;
    private readonly IPriceFormatter _priceFormatter;

    private readonly IMemberAccessGate _gate;
    private readonly Synergos.CMS.Web.Services.ViajesDelViajero _viajes;

    public TravelController(
        IRoomAvailabilityProvider hotels,
        IFlightAvailabilityProvider flights,
        ICarRentalProvider cars,
        ITravelCartService cart,
        IStayContentProvider stays,
        IPriceFormatter priceFormatter,
        IMemberAccessGate gate)
    {
        _hotels = hotels;
        _flights = flights;
        _cars = cars;
        _cart = cart;
        _stays = stays;
        _priceFormatter = priceFormatter;
        _gate = gate;
        _viajes = new Synergos.CMS.Web.Services.ViajesDelViajero(cart);
    }


    // ── Identidad server-trusted (molde de los otros cinco verticales) ──────────
    //
    // "Mis viajes" salía de `?traveler=<email>`: escribiendo el correo de alguien se
    // obtenía su itinerario —con fechas—, que además dice cuándo no está en su casa.
    //
    // Lo que NO se toca, a propósito: `order/{orderRef}` y su cancelación. Ese ref es
    // `trip_{Guid.NewGuid():N}` (128 bits): TENERLO es la autorización. Es el patrón de
    // URL-capacidad, y es lo que permite que quien compró como invitado —sin cuenta—
    // pueda volver a ver y cancelar su reserva. Pedirle sesión rompería la compra de
    // invitado sin cerrar nada.

    /// <summary>
    /// Exige sesión; devuelve el correo server-trusted. 401 si es anónimo. Quién viaja y qué viaje es suyo lo decide
    /// <see cref="Synergos.CMS.Web.Services.ViajesDelViajero"/>, lo mismo que la lectura genérica (D-VERT-3.1b).
    /// </summary>
    private (IActionResult? denied, string travelerId) RequireTraveler()
    {
        if (Synergos.CMS.Web.Services.ViajesDelViajero.Correo(_gate) is not { } email)
        {
            return (Unauthorized(new { error = "Se requiere iniciar sesión." }), string.Empty);
        }
        return (null, email);
    }

    // ── 1. Search hotel ────────────────────────────────────────────
    // GET /api/travel/search/hotel?checkIn=&checkOut=&adults=&children=
    [HttpGet("search/hotel")]
    public async Task<IActionResult> SearchHotel(
        [FromQuery] DateOnly checkIn,
        [FromQuery] DateOnly checkOut,
        [FromQuery] int adults = 2,
        [FromQuery] int children = 0,
        [FromQuery] string? destination = null,
        CancellationToken cancellationToken = default)
    {
        if (checkOut <= checkIn)
        {
            return BadRequest(new { error = "checkOut debe ser posterior a checkIn." });
        }

        var rooms = new[] { new RoomOccupancy(Math.Max(1, adults), BuildChildAges(children)) };

        IReadOnlyList<RoomOffer> offers;
        try
        {
            offers = await _hotels.SearchAsync(new AvailabilityQuery(checkIn, checkOut, rooms), cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Motivo() });
        }

        // Geo por oferta (mapa SH-8): cada room type pertenece a una estadía
        // sembrada del IStayContentProvider — resolver una vez por código.
        var staysByRoomType = await BookingController.EstadiasPorCodigoAsync(_stays, offers, cancellationToken);

        // El destino que se escribe filtra por la ciudad (o la región) de la estadía; antes se ignoraba y salían todas
        // (D-016-C25). Sin destino, todas LAS QUE TIENEN ESTADÍA: una habitación que ninguna estadía declara —el código
        // que llega antes que su contenido— no se ofrece (D-REL-2).
        var lugar = DestinoDe(destination);
        var noches = checkOut.DayNumber - checkIn.DayNumber;
        var results = offers
            .Where(o => staysByRoomType.GetValueOrDefault(o.RoomTypeCode) is { } s
                && (lugar.Length == 0 || Plegar(s.City) == lugar || Plegar(s.Region) == lugar))
            .Select(o =>
        {
            var stay = staysByRoomType.GetValueOrDefault(o.RoomTypeCode);
            var regimen = BookingController.RegimenDe(o.BoardBasis);
            return new HotelOfferDto(
                OfferId: $"{o.RoomTypeCode}/{o.RatePlanCode}",
                Product: TravelProductType.Hotel.ToString(),
                RoomTypeCode: o.RoomTypeCode,
                RoomTypeName: o.RoomTypeName,
                RatePlanCode: o.RatePlanCode,
                BoardBasis: o.BoardBasis,
                Refundable: o.Refundable,
                RoomsLeft: o.RoomsLeft,
                Price: o.TotalPrice,
                PriceFormatted: _priceFormatter.Format(o.TotalPrice, o.Currency),
                Currency: o.Currency,
                // ADR 0083: la UI lee title/subtitle/rating top-level. Title = nombre de
                // la estadía si resolvió, si no el room type; subtitle compone tipo + régimen;
                // rating deriva del promedio de reviews de la estadía (null si no resolvió).
                Title: stay?.Name ?? o.RoomTypeName,
                Subtitle: regimen.Length > 0 ? $"{o.RoomTypeName} · {regimen}" : o.RoomTypeName,
                StayId: stay?.StayId,
                StayName: stay?.Name,
                City: stay?.City,
                Geo: stay is null ? null : new GeoDto(stay.Geo.Lat, stay.Geo.Lng),
                // Sin opiniones no hay valoración que mostrar.
                Rating: stay is { Reviews.Count: > 0 } ? stay.Reviews.Average : null,
                Board: regimen,
                PriceNote: $"por {noches} {(noches == 1 ? "noche" : "noches")}");
        }).ToList();

        return Ok(new { offers = results });
    }

    // ── 2. Search flight ───────────────────────────────────────────
    // GET /api/travel/search/flight?origin=&destination=&departDate=&returnDate=&adults=&children=&infants=
    [HttpGet("search/flight")]
    public async Task<IActionResult> SearchFlight(
        [FromQuery] string origin,
        [FromQuery] string destination,
        [FromQuery] DateOnly departDate,
        [FromQuery] DateOnly? returnDate = null,
        [FromQuery] int adults = 1,
        [FromQuery] int children = 0,
        [FromQuery] int infants = 0,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(destination))
        {
            return BadRequest(new { error = "origin y destination son requeridos." });
        }

        IReadOnlyList<FlightOption> options;
        try
        {
            options = await _flights.SearchAsync(
                new FlightSearchQuery(origin.Trim(), destination.Trim(), departDate, returnDate, Math.Max(1, adults), children, infants),
                cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Motivo() });
        }

        var results = options.SelectMany(o => o.Fares.Select(f => new FlightOfferDto(
            OfferId: f.FareCode,
            Product: TravelProductType.Flight.ToString(),
            FlightId: o.FlightId,
            Origin: o.Segments[0].Origin,
            Destination: o.Segments[^1].Destination,
            Stops: o.Stops,
            TotalDurationMinutes: o.TotalDurationMinutes,
            Cabin: f.Cabin,
            FamilyName: f.FamilyName,
            Refundable: f.Refundable,
            BaggageIncluded: f.BaggageIncluded,
            Price: f.TotalPrice,
            PriceFormatted: _priceFormatter.Format(f.TotalPrice, f.Currency),
            Currency: f.Currency,
            // ADR 0083: la UI exige title (sin él descarta la oferta) y lee subtitle top-level.
            Title: $"{o.Segments[0].Origin} → {o.Segments[^1].Destination}",
            // La familia va como chip y no en el subtítulo: la línea del carrito ya la suma al agregar.
            Subtitle: $"{o.FlightId} · {Escalas(o.Stops)} · {Duracion(o.TotalDurationMinutes)}",
            Badges: [f.FamilyName],
            // La UI agrega un vuelo desde su tablero de familias: sin ninguna, no hay qué elegir. Cada oferta ES una
            // tarifa, así que trae la suya, con su código como id (el productRef con que se reserva).
            FareFamilies: [new FareFamilyDto(f.FareCode, f.FamilyName, f.TotalPrice, f.Currency, Ventajas(f))]))).ToList();

        return Ok(new { offers = results });
    }

    private static IReadOnlyList<string> Ventajas(FlightFare tarifa) => new (bool Tiene, string Texto)[]
    {
        (tarifa.BaggageIncluded, "Equipaje incluido"),
        (tarifa.ChangesAllowed, "Cambios permitidos"),
        (tarifa.Refundable, "Reembolsable"),
    }.Where(v => v.Tiene).Select(v => v.Texto).ToList();

    // ── 3. Search car ──────────────────────────────────────────────
    // GET /api/travel/search/car?pickupLocation=&dropoffLocation=&pickupDate=&dropoffDate=
    // travel-shell pregunta con su CarCriteria (?location=&pickUp=&dropOff=); ADR 0083: el borde acepta
    // esos nombres, y los de antes siguen valiendo.
    [HttpGet("search/car")]
    public async Task<IActionResult> SearchCar(
        [FromQuery] string? pickupLocation = null,
        [FromQuery] DateOnly? pickupDate = null,
        [FromQuery] DateOnly? dropoffDate = null,
        [FromQuery] string? dropoffLocation = null,
        [FromQuery] string? location = null,
        [FromQuery] DateOnly? pickUp = null,
        [FromQuery] DateOnly? dropOff = null,
        CancellationToken cancellationToken = default)
    {
        var lugar = string.IsNullOrWhiteSpace(pickupLocation) ? location : pickupLocation;
        var retiro = pickupDate ?? pickUp;
        var devolucion = dropoffDate ?? dropOff;
        if (string.IsNullOrWhiteSpace(lugar))
        {
            return BadRequest(new { error = "pickupLocation es requerido." });
        }
        if (retiro is null || devolucion is null || devolucion <= retiro)
        {
            return BadRequest(new { error = "dropoffDate debe ser posterior a pickupDate." });
        }

        IReadOnlyList<CarOffer> offers;
        try
        {
            offers = await _cars.SearchAsync(
                new CarRentalQuery(lugar.Trim(), dropoffLocation?.Trim(), retiro.Value, devolucion.Value),
                cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Motivo() });
        }

        var results = offers.Select(c => new CarOfferDto(
            OfferId: c.CategoryCode,
            Product: TravelProductType.Car.ToString(),
            CategoryName: c.CategoryName,
            SippCode: c.SippCode,
            Provider: c.Provider,
            Transmission: c.Transmission,
            AirConditioning: c.AirConditioning,
            Days: c.Days,
            PricePerDayFormatted: _priceFormatter.Format(c.PricePerDay, c.Currency),
            Price: c.TotalPrice,
            PriceFormatted: _priceFormatter.Format(c.TotalPrice, c.Currency),
            Currency: c.Currency,
            // ADR 0083: title/subtitle top-level y las facetas que la UI pinta tal cual (#27).
            Title: c.CategoryName,
            Subtitle: $"{c.Provider} · {Transmision(c.Transmission)}{(c.AirConditioning ? " · A/C" : string.Empty)}",
            CarCategory: c.CategoryName,
            CarTransmission: Transmision(c.Transmission))).ToList();

        return Ok(new { offers = results });
    }

    private static string Escalas(int escalas) => escalas switch
    {
        0 => "Directo",
        1 => "1 escala",
        _ => $"{escalas} escalas",
    };

    private static string Duracion(int minutos) => minutos % 60 == 0 ? $"{minutos / 60}h" : $"{minutos / 60}h {minutos % 60}m";

    private static string Transmision(string transmision) => transmision.Trim().ToLowerInvariant() switch
    {
        "manual" => "Manual",
        "automatic" => "Automático",
        _ => transmision.Trim(),
    };

    // ── 4. Checkout ────────────────────────────────────────────────
    // POST /api/travel/checkout { items:[{product,offerId,label,price,currency}], guest:{name,email} }
    [HttpPost("checkout")]
    public async Task<IActionResult> Checkout(
        [FromBody] CheckoutRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || request.Items is null || request.Items.Count == 0)
        {
            return BadRequest(new { error = "Se requiere al menos un ítem en el carrito." });
        }
        if (request.Guest is null || string.IsNullOrWhiteSpace(request.Guest.Name) || string.IsNullOrWhiteSpace(request.Guest.Email))
        {
            return BadRequest(new { error = "Se requieren el nombre y el email del viajero." });
        }

        var items = new List<TravelCartItem>(request.Items.Count);
        foreach (var dto in request.Items)
        {
            if (!Enum.TryParse<TravelProductType>(dto.Product, ignoreCase: true, out var product))
            {
                return BadRequest(new { error = $"Producto desconocido: '{dto.Product}'." });
            }
            var currency = string.IsNullOrWhiteSpace(dto.Currency) ? "COP" : dto.Currency.Trim();

            // El periodo es obligatorio (HU #40) y se rechaza acá, sin salir a la red:
            // un apartado de Api.Booking ES una ventana sobre un recurso. No se deriva
            // de OfferId — inventar una convención sobre un identificador opaco es el
            // error que costó una vuelta en la HU #25.
            if (dto.Start is null || dto.End is null)
            {
                return BadRequest(new { error = $"El ítem '{dto.Label ?? dto.OfferId}' no declara periodo (start/end)." });
            }

            items.Add(new TravelCartItem(
                product,
                dto.OfferId?.Trim() ?? string.Empty,
                dto.Label?.Trim() ?? string.Empty,
                dto.Price,
                currency,
                dto.Start.Value,
                dto.End.Value));
        }

        TravelCheckoutResult result;
        try
        {
            result = await _cart.CheckoutAsync(
                items,
                new TravelGuest(request.Guest.Name.Trim(), request.Guest.Email.Trim()),
                cancellationToken);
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
            Currency: result.Currency));
    }

    // ── 5. Confirm ─────────────────────────────────────────────────
    // POST /api/travel/confirm { orderRef }
    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm(
        [FromBody] ConfirmRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.OrderRef))
        {
            return BadRequest(new { error = "orderRef es requerido." });
        }

        TravelConfirmationResult result;
        try
        {
            result = await _cart.ConfirmAsync(request.OrderRef.Trim(), cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return NotFound(new { error = ex.Motivo() });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Motivo() });
        }

        var items = result.Items.Select(i => new ConfirmItemDto(
            Product: i.Product.ToString(),
            OfferId: i.OfferId,
            Label: i.Label,
            ReservationId: i.ReservationId,
            Status: i.Status,
            Price: i.Price,
            PriceFormatted: _priceFormatter.Format(i.Price, i.Currency),
            Currency: i.Currency)).ToList();

        return Ok(new ConfirmResponse(
            Status: result.Status,
            ConfirmationCode: result.ConfirmationCode,
            OrderRef: result.OrderRef,
            Items: items));
    }

    // ── 6. Trips ("Mis viajes") ────────────────────────────────────
    // GET /api/travel/trips?traveler=<email> → { trips:[...] }
    [HttpGet("trips")]
    public async Task<IActionResult> Trips(CancellationToken cancellationToken)
    {
        var (denied, _) = RequireTraveler();
        if (denied is not null) { return denied; }

        var trips = await _viajes.DelViajeroAsync(_gate, cancellationToken);
        return Ok(new TripsResponse(trips.Select(ToTripDto).ToList()));
    }

    // ── 7. Detalle de la orden de viaje (MMB) ──────────────────────
    // GET /api/travel/order/{orderRef} → { trip:{...} }
    [HttpGet("order/{orderRef}")]
    public async Task<IActionResult> Order(string orderRef, CancellationToken cancellationToken)
    {
        var order = await _cart.GetOrderAsync(orderRef, cancellationToken);
        if (order is null)
        {
            return NotFound(new { error = "Orden de viaje no encontrada." });
        }
        return Ok(new { trip = ToTripDto(order) });
    }

    // ── 8. Cancelar orden (MMB v1) ─────────────────────────────────
    // POST /api/travel/order/{orderRef}/cancel → { status, refunded, ... }
    [HttpPost("order/{orderRef}/cancel")]
    public async Task<IActionResult> CancelOrder(string orderRef, CancellationToken cancellationToken)
    {
        TravelCancellationResult result;
        try
        {
            result = await _cart.CancelOrderAsync(orderRef, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return NotFound(new { error = ex.Motivo() });
        }

        return Ok(new CancelOrderResponse(
            Status: result.Status,
            Refunded: result.Refunded,
            RefundAmount: result.RefundAmount,
            RefundAmountFormatted: _priceFormatter.Format(result.RefundAmount, result.Currency),
            Currency: result.Currency,
            OrderRef: result.OrderRef));
    }

    // ── 9. Ficha de estadía rica ───────────────────────────────────
    // GET /api/travel/stay/{id} → { stay:{gallery,amenities,description,specs,geo,reviews} }
    // {id} = stayId ("ctg-getsemani") o room type code ("DLX").
    [HttpGet("stay/{id}")]
    public async Task<IActionResult> Stay(string id, CancellationToken cancellationToken)
    {
        var stay = await _stays.GetStayAsync(id, cancellationToken);
        if (stay is null)
        {
            return NotFound(new { error = "Estadía no encontrada." });
        }

        return Ok(new
        {
            stay = new StayDto(
                StayId: stay.StayId,
                Name: stay.Name,
                City: stay.City,
                Region: stay.Region,
                Address: stay.Address,
                Description: stay.Description,
                Gallery: stay.Gallery,
                Images: stay.Gallery,
                Amenities: stay.Amenities,
                Specs: stay.Specs.Select(s => new StaySpecDto(s.Label, s.Value)).ToList(),
                Geo: new GeoDto(stay.Geo.Lat, stay.Geo.Lng),
                Reviews: new StayReviewsDto(
                    Average: stay.Reviews.Average,
                    Count: stay.Reviews.Count,
                    Highlight: stay.Reviews.Highlight,
                    Categories: stay.Reviews.Categories
                        .Select(c => new StayReviewCategoryDto(c.Category, c.Score)).ToList()),
                RoomTypeCodes: stay.RoomTypeCodes,
                // ADR 0083: la UI lee rating + reviewCount top-level (además del bloque
                // reviews anidado, que se conserva para consumers existentes).
                Rating: stay.Reviews.Average,
                ReviewCount: stay.Reviews.Count,
                // rates[] mínimo derivado de RoomTypeCodes: la disponibilidad/precio vive
                // en IRoomAvailabilityProvider, no en el contenido de la estadía — aquí solo
                // se expone el código de tipo de habitación para que rates[] deje de ser undefined.
                Rates: stay.RoomTypeCodes.Select(c => new StayRateDto(c)).ToList()),
        });
    }

    // ── Helpers ────────────────────────────────────────────────────

    private TripDto ToTripDto(TravelOrder order) => new(
        OrderRef: order.OrderRef,
        Status: order.Status,
        ConfirmationCode: order.ConfirmationCode,
        GuestName: order.GuestName,
        GuestEmail: order.GuestEmail,
        CurrentStage: order.CurrentStage,
        Total: order.Total,
        TotalFormatted: _priceFormatter.Format(order.Total, order.Currency),
        Currency: order.Currency,
        CreatedAt: order.CreatedAt,
        UpdatedAt: order.UpdatedAt,
        Items: order.Items.Select(i => new TripItemDto(
            Product: i.Product.ToString(),
            OfferId: i.OfferId,
            Label: i.Label,
            ReservationId: i.ReservationId,
            Status: i.Status,
            Price: i.Price,
            PriceFormatted: _priceFormatter.Format(i.Price, i.Currency),
            Currency: i.Currency,
            Title: i.Label)).ToList(),
        Ref: order.OrderRef,
        Title: TituloDelViaje(order));

    /// <summary>
    /// Cómo se llama un viaje en «Mis viajes»: lo que reservó, parte por parte, como lo nombra la puerta; sin partes, su
    /// código. Lote 10, 006-H1: travel-shell lee <c>ref</c> y <c>title</c> y descartaba cada viaje que no los traía.
    /// </summary>
    private static string TituloDelViaje(TravelOrder order)
    {
        var partes = order.Items.Select(i => i.Label.Trim()).Where(l => l.Length > 0).ToList();
        return partes.Count > 0 ? string.Join(" · ", partes) : order.ConfirmationCode ?? order.OrderRef;
    }

    // El stub de hoteles solo necesita ocupación por habitación; sin edades reales
    // en la query, sembramos edades de niño (8) para satisfacer "niño con adulto".
    private static IReadOnlyList<int> BuildChildAges(int children)
        => children <= 0 ? Array.Empty<int>() : Enumerable.Repeat(8, children).ToList();

    // ── Request DTOs ───────────────────────────────────────────────

    // `Start`/`End` son nullable en el DTO y OBLIGATORIOS en el dominio, a propósito:
    // así un cliente que no los mande recibe un 400 que los nombra, en vez de un 415
    // de deserialización que no dice cuál falta (HU #40).
    public sealed record CartItemDto(
        string Product,
        string? OfferId,
        string? Label,
        decimal Price,
        string? Currency,
        DateTimeOffset? Start,
        DateTimeOffset? End);
    public sealed record GuestDto(string Name, string Email);
    public sealed record CheckoutRequest(IReadOnlyList<CartItemDto> Items, GuestDto Guest);
    public sealed record ConfirmRequest(string OrderRef);

    // ── Response DTOs (JSON estable para la UI) ─────────────────────

    public sealed record HotelOfferDto(
        string OfferId, string Product, string RoomTypeCode, string RoomTypeName, string RatePlanCode,
        string BoardBasis, bool Refundable, int RoomsLeft, decimal Price, string PriceFormatted, string Currency,
        string Title, string Subtitle,
        string? StayId = null, string? StayName = null, string? City = null, GeoDto? Geo = null,
        double? Rating = null, string Board = "", string PriceNote = "");

    /// <summary>La ciudad del destino que se escribió («Cartagena, Colombia» → «cartagena»), sin tildes ni mayúsculas.</summary>
    internal static string DestinoDe(string? destino) => Plegar((destino ?? string.Empty).Split(',')[0]);

    /// <summary>Un texto sin tildes, sin mayúsculas y sin espacios de sobra, para comparar lugares.</summary>
    internal static string Plegar(string? texto)
    {
        var descompuesto = (texto ?? string.Empty).Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        return new string(descompuesto.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)
            != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
    }

    public sealed record GeoDto(double Lat, double Lng);

    public sealed record FlightOfferDto(
        string OfferId, string Product, string FlightId, string Origin, string Destination, int Stops,
        int TotalDurationMinutes, string Cabin, string FamilyName, bool Refundable, bool BaggageIncluded,
        decimal Price, string PriceFormatted, string Currency,
        string Title, string Subtitle, IReadOnlyList<string> Badges, IReadOnlyList<FareFamilyDto> FareFamilies);

    public sealed record FareFamilyDto(string Id, string Label, decimal Amount, string Currency, IReadOnlyList<string> Perks);

    public sealed record CarOfferDto(
        string OfferId, string Product, string CategoryName, string SippCode, string Provider,
        string Transmission, bool AirConditioning, int Days, string PricePerDayFormatted,
        decimal Price, string PriceFormatted, string Currency,
        string Title, string Subtitle, string CarCategory, string CarTransmission);

    public sealed record CheckoutResponse(
        string OrderRef, string PaymentSessionId, decimal Amount, string AmountFormatted, string Currency);

    public sealed record ConfirmItemDto(
        string Product, string OfferId, string Label, string ReservationId, string Status,
        decimal Price, string PriceFormatted, string Currency);

    public sealed record ConfirmResponse(
        string Status, string ConfirmationCode, string OrderRef, IReadOnlyList<ConfirmItemDto> Items);

    /// <summary>
    /// Un viaje de «Mis viajes». <c>Ref</c> y <c>Title</c> son las claves que lee travel-shell (ADR 0083: la UI es la
    /// fuente de verdad); las demás siguen como estaban.
    /// </summary>
    public sealed record TripDto(
        string OrderRef, string Status, string? ConfirmationCode, string GuestName, string GuestEmail,
        string? CurrentStage, decimal Total, string TotalFormatted, string Currency,
        DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, IReadOnlyList<TripItemDto> Items,
        string Ref, string Title);

    /// <summary>Una parte de un viaje de «Mis viajes»: la de la confirmación, más el <c>Title</c> que lee travel-shell.</summary>
    public sealed record TripItemDto(
        string Product, string OfferId, string Label, string ReservationId, string Status,
        decimal Price, string PriceFormatted, string Currency, string Title);

    public sealed record TripsResponse(IReadOnlyList<TripDto> Trips);

    public sealed record CancelOrderResponse(
        string Status, bool Refunded, decimal RefundAmount, string RefundAmountFormatted,
        string Currency, string OrderRef);

    public sealed record StaySpecDto(string Label, string Value);

    public sealed record StayReviewCategoryDto(string Category, double Score);

    public sealed record StayReviewsDto(
        double Average, int Count, string Highlight, IReadOnlyList<StayReviewCategoryDto> Categories);

    public sealed record StayRateDto(string RoomTypeCode);

    public sealed record StayDto(
        string StayId, string Name, string City, string Region, string Address, string Description,
        IReadOnlyList<string> Gallery, IReadOnlyList<string> Images, IReadOnlyList<string> Amenities,
        IReadOnlyList<StaySpecDto> Specs,
        GeoDto Geo, StayReviewsDto Reviews, IReadOnlyList<string> RoomTypeCodes,
        double Rating, int ReviewCount, IReadOnlyList<StayRateDto> Rates);
}
