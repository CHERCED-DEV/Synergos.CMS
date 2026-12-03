using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Services;
using Synergos.CMS.Web.Services.Gobierno;
using Synergos.CMS.Web.Services.Lecturas;

namespace Synergos.CMS.Web.Controllers;

/// <summary>
/// API JSON del marketplace (dominio Tienda). Es el equivalente e-commerce del
/// <see cref="BookingController"/>/<see cref="TravelController"/>: delega la
/// búsqueda facetada + detalle del producto (PDP) a
/// <see cref="IProductCatalogProvider"/> y el flujo transaccional
/// checkout → pagar → confirmar a <see cref="IShopOrderService"/>, formateando
/// precios es-CO con <see cref="IPriceFormatter"/>. Expone el contrato que el
/// módulo Angular <c>storefront-module</c> consume:
/// <c>GET search · GET product/{id} · POST checkout · POST confirm · GET orders</c>.
/// OLA 1 Tienda (entrega A, fase T0) agrega la cara post-venta + cuenta:
/// wishlist/listas (<see cref="IUserCollection"/>), tracking de la orden
/// (<see cref="IOrderTrackingService"/>), devoluciones/RMA
/// (<see cref="IReturnService"/>) y mensajería comprador↔vendedor
/// (<see cref="IMessagingService"/>).
/// </summary>
/// <remarks>
/// Coexiste con <c>ShopController</c> (route <c>api/shop/cart</c>, carrito cookie
/// del visitante vía <see cref="ICartService"/>) sin tocarlo: este controller
/// monta los endpoints de catálogo/órdenes bajo <c>api/shop</c> (search/product/
/// checkout/confirm/orders), que no colisionan con los del carrito. La clase se
/// llama distinto (MVC requiere nombres únicos) pero la URL respeta el contrato.
///
/// La capa Web SOLO orquesta y mapea a DTOs JSON estables — toda la lógica vive
/// en los seams (Application, sin Umbraco — ADR 0002). Los seams se cambian por
/// adapters reales (Examine/Algolia para el catálogo; Stripe/Wompi/PayU para el
/// pago; OMS/DB para las órdenes) sin tocar este controller. API pública (sin
/// auth-gate): el comprador no necesita login para buscar/comprar; el orderRef es
/// la credencial para confirm, y el email del comprador agrupa su historial.
///
/// <para><b>Sus lecturas son interinas</b> (014-despiece-tienda, I4): la tienda las lee de las lecturas genéricas
/// <c>api/lecturas/{vertical}/…</c>, con forma neutra de vertical, y éstas siguen vivas para quien todavía las pida
/// y como vuelta atrás (<c>LecturasBase</c> vacía). Cada GET dice cuál la reemplaza. Las escrituras siguen siendo de
/// la tienda.</para>
/// </remarks>
[ApiController]
[Route("api/shop")]
public sealed class ShopCatalogController : ControllerBase
{
    /// <summary>La lista de deseos: la misma colección que lee <c>api/lecturas/tienda/colecciones</c> (D-VERT-3.1b).</summary>
    private const string DefaultCollection = Synergos.CMS.Web.Services.Lecturas.LecturaDeColeccionesDeLaTienda.Deseos;

    /// <summary>
    /// Productos por página de la PLP. El tope duro lo pone <c>CatalogSettings.MaxTake</c>
    /// en el motor: aquí solo está el default cuando el cliente no pide tamaño.
    /// </summary>
    private const int DefaultPageSize = 12;

    private readonly IProductCatalogProvider _catalog;
    private readonly IShopOrderService _orders;
    private readonly IPriceFormatter _priceFormatter;
    private readonly IUserCollection _collections;
    private readonly IOrderTrackingService _tracking;
    private readonly IReturnService _returns;
    private readonly IMessagingService _messaging;
    private readonly IMemberAccessGate _gate;

    /// <summary>
    /// Prueba social (T10, ADR 0114). El rating se resuelve AQUÍ y no en
    /// <see cref="IShopQuery"/> porque aquel seam es SÍNCRONO: bajarlo allí obligaría a un
    /// sync-over-async, y además metería un agregado de UGC dentro de un tipo de dominio del
    /// catálogo. La acción ya es el sitio donde se compone la respuesta.
    /// </summary>
    private readonly ICatalogSocialProof _socialProof;

    /// <summary>
    /// Resolución por SKU para <c>GET products/sku/{sku}</c>. Es el MISMO seam que usa el
    /// renderer Razor <c>Elements/Shop/ProductCard.cshtml</c>: así el respaldo SSR y la
    /// tarjeta ya hidratada no pueden mostrar datos distintos del mismo producto.
    /// </summary>
    private readonly IShopQuery _shopQuery;

    /// <summary>El reloj: de él sale el día de una reseña.</summary>
    private readonly TimeProvider _reloj;

    /// <summary>La zona del sitio (<c>Synergos:Listados:ZonaHoraria</c>). Sin ella, UTC.</summary>
    private readonly TimeZoneInfo _zona;

    /// <summary>Quién es personal de la tienda (<c>Synergos:Tienda:RolesDelPersonal</c>). Sin ella, <c>admin</c>.</summary>
    private readonly IOptionsMonitor<TiendaSettings>? _tienda;

    public ShopCatalogController(
        IProductCatalogProvider catalog,
        IShopOrderService orders,
        IPriceFormatter priceFormatter,
        IUserCollection collections,
        IOrderTrackingService tracking,
        IReturnService returns,
        IMessagingService messaging,
        IMemberAccessGate gate,
        IShopQuery shopQuery,
        ICatalogSocialProof socialProof,
        TimeProvider? reloj = null,
        IOptions<ListadosSettings>? listados = null,
        IOptionsMonitor<TiendaSettings>? tienda = null)
    {
        _reloj = reloj ?? TimeProvider.System;
        _zona = listados?.Value.Zona() ?? TimeZoneInfo.Utc;
        _tienda = tienda;
        _socialProof = socialProof;
        _catalog = catalog;
        _orders = orders;
        _priceFormatter = priceFormatter;
        _collections = collections;
        _tracking = tracking;
        _returns = returns;
        _messaging = messaging;
        _gate = gate;
        _shopQuery = shopQuery;
    }

    /// <summary>Los roles del personal de la tienda, como los pide <see cref="IMemberAccessGate.HasAnyRole"/>.</summary>
    private string Personal => _tienda?.CurrentValue.PersonalCsv() ?? TiendaSettings.RolPorDefecto;

    // ── T2 (doc 25) — identidad de confianza-servidor ──────────────
    // La identidad del comprador SIEMPRE se deriva de la sesión (cookie → gate),
    // nunca del body/query. RequireMember gatea la lectura-de-lo-propio + gestión.

    /// <summary>
    /// Exige un Member autenticado. Devuelve (401, default) si es anónimo, o
    /// (null, actorKey) con la key server-trusted si hay sesión. Molde de
    /// <c>DashboardApiController</c>/<c>HealthcareApiController</c> — el guard
    /// decide 401, el endpoint decide qué hace con actorKey.
    /// </summary>
    private (IActionResult? denied, Guid actorKey) RequireMember()
    {
        if (!_gate.IsAuthenticated || _gate.CurrentMemberKey is not Guid actorKey)
        {
            return (Unauthorized(new { error = "Se requiere iniciar sesión." }), default);
        }
        return (null, actorKey);
    }

    /// <summary>
    /// Igual que <see cref="RequireMember"/> pero devuelve el EMAIL server-trusted de la
    /// sesión, para las superficies llaveadas por email (wishlist y mensajería usan
    /// <c>IUserCollection</c>/<c>IMessagingService</c>, cuyo <c>owner</c>/<c>from</c> es un
    /// email, no un <see cref="System.Guid"/>).
    /// </summary>
    /// <remarks>
    /// La identidad la pone el SERVIDOR, nunca el cliente — mismo cierre que <c>Orders</c>
    /// aplicó al IDOR del historial (el <c>?customer=</c> se ignora). Antes, wishlist y
    /// bandeja tomaban el email de un parámetro enumerable: cualquiera leía y MUTABA la lista
    /// de deseos ajena y leía hilos privados ajenos con solo conocer un correo. Un member sin
    /// email en la sesión es un estado imposible del flujo autenticado — se trata como 401.
    /// </remarks>
    private (IActionResult? denied, string email) RequireMemberEmail()
    {
        if (!_gate.IsAuthenticated || string.IsNullOrWhiteSpace(_gate.CurrentMemberEmail))
        {
            return (Unauthorized(new { error = "Se requiere iniciar sesión." }), string.Empty);
        }
        return (null, _gate.CurrentMemberEmail.Trim());
    }

    /// <summary>
    /// Guard de ownership por-orden (defensa en profundidad). El orderRef ya es
    /// una credencial bearer inadivinable (ord_{guid:N}) — el self-service de
    /// invitado depende de ella y no se rompe. Pero si la orden TIENE dueño
    /// (la colocó un member logueado), ningún OTRO member autenticado puede
    /// tocarla; admin overridea. Cierra el acceso cruzado entre members sin
    /// gatear el flujo de invitado.
    /// </summary>
    /// <summary>
    /// Exige personal de tienda. Las transiciones de un RMA
    /// (aprobar/rechazar/recibir/reembolsar) son decisiones del COMERCIANTE, no
    /// del comprador: la máquina de estados de <see cref="IReturnService"/> no
    /// tiene ni una transición que le corresponda al cliente. El cliente ABRE el
    /// RMA (<c>POST order/{orderRef}/return</c>, que sí es suyo y va gateado por
    /// <see cref="DenyIfForeignMember"/>); de ahí en adelante decide la tienda.
    /// </summary>
    /// <remarks>
    /// Gatea con los roles del personal que declara el despliegue (<c>Synergos:Tienda:RolesDelPersonal</c>,
    /// <c>admin</c> por defecto): la decisión de producto que esto esperaba la tomó el arquitecto en el lote 12
    /// (013-P1 = A, una tienda operada por su personal). Es el mismo valor que el override de ownership de
    /// abajo y que las entradas de la puerta de los flujos del personal.
    /// </remarks>
    private IActionResult? RequireShopStaff()
    {
        if (!_gate.IsAuthenticated)
        {
            return Unauthorized(new { error = "Se requiere iniciar sesión." });
        }
        if (!_gate.HasAnyRole(Personal))
        {
            // 403 directo y no Forbid(), por lo mismo que DenyIfForeignMember.
            return StatusCode(StatusCodes.Status403Forbidden);
        }
        return null;
    }

    private IActionResult? DenyIfForeignMember(ShopOrder order)
    {
        if (order.OwnerMemberKey is Guid owner
            && _gate.IsAuthenticated
            && _gate.CurrentMemberKey != owner
            && !_gate.HasAnyRole(Personal))
        {
            // StatusCode(403) directo, NO Forbid(): con auth de members Forbid()
            // redirige al login (302); un API quiere el 403 limpio (molde
            // HealthcareApiController/DashboardApiController).
            return StatusCode(StatusCodes.Status403Forbidden);
        }
        return null;
    }

    // ── 1. Search ──────────────────────────────────────────────────
    // GET /api/shop/search?q=&category=&brand=&minRating=&sort=
    // Las facetas seleccionadas llegan como query params nombrados (brand,
    // minRating) y se reenvían al provider; la respuesta trae los productos +
    // las facetas derivadas para refinar la PLP sin recargar.
    // Interina (014-despiece-tienda, I4): la lectura genérica es GET api/lecturas/{vertical}/catalogo.
    [HttpGet("search")]
    public async Task<IActionResult> Search(
        [FromQuery] string? q,
        [FromQuery] string? category,
        [FromQuery] string? brand,
        [FromQuery] string? minRating,
        [FromQuery] string? sort,
        [FromQuery] int? page,
        [FromQuery] int? take,
        CancellationToken cancellationToken)
    {
        var facets = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        // category va por AQUÍ y no por el parámetro suelto de abajo: la UI la manda dentro
        // de criteria.facets (storefront.ts fija category:'' siempre), o sea CSV como las
        // demás. Dejarla fuera de AddFacet resucitaba el mismo bug de multi-valor en el eje
        // de categoría: ?category=Hogar,Deportes devolvía CERO teniendo 2 y 2.
        AddFacet(facets, "category", category);
        AddFacet(facets, "brand", brand);
        AddFacet(facets, "minRating", minRating);
        // La oferta (014-despiece-tienda, I5) llega como las demás facetas, `oferta=En oferta`. Se lee de la query y no
        // de un parámetro más: la firma la usan las pruebas por posición, y el token de cancelación va último.
        AddFacet(facets, CatalogoDeLaTienda.CampoDeLaOferta, HttpContext?.Request.Query[CatalogoDeLaTienda.CampoDeLaOferta].ToString());

        // page es 1-based en la UI (shop-api.client.ts:307 manda ?page=N solo si N>1); Skip
        // es 0-based. Una page<1 se trata como la 1: un enlace roto no merece un 400.
        var pageSize = take is > 0 ? take.Value : DefaultPageSize;
        var pageNumber = page is > 0 ? page.Value : 1;

        // La multiplicación se hace en long y se capa: (page-1)*pageSize con un ?page= grande
        // DESBORDA int y sale NEGATIVO, y un Skip negativo el motor lo trata como 0 — o sea
        // que ?page=1431655766 devolvería la PÁGINA 1 como si nada, en vez de vacío.
        var skip = (int)Math.Min((long)(pageNumber - 1) * pageSize, int.MaxValue);

        var result = await _catalog.SearchAsync(
            new ProductQuery(
                Text: q,
                Facets: facets.Count > 0 ? facets : null,
                Sort: sort,
                Skip: skip,
                Take: pageSize),
            cancellationToken);

        // D-016-Y2: la tarjeta pide la foto a su ancho; la ficha del producto conserva la grande.
        var products = result.Products.Select(ToProductDto).Select(ConFotoDeTarjeta).ToList();
        // La UI (shop-api.client.ts:411 normalizeFacets) lee entry['key']; el backend
        // reshapea a esa clave (UI = fuente de verdad). Antes emitía 'field' → las
        // facetas se descartaban silenciosamente y el PLP quedaba sin filtros.
        var facetDtos = result.Facets.Select(f => new FacetDto(
            Key: f.Field,
            Label: f.Label,
            Kind: f.Kind,
            // La UI ya leía v['label'] (normalizeFacets:430) y caía al valor crudo cuando
            // faltaba — por eso el chip de rating se pintaba "4.0" en vez de "4 estrellas o
            // más". El label existía en el motor y se perdía aquí.
            Values: f.Values.Select(v => new FacetValueDto(v.Value, v.Count, v.Label ?? v.Value)).ToList())).ToList();

        return Ok(new SearchResponse(Products: products, Facets: facetDtos, Total: result.Total));
    }

    /// <summary>
    /// Añade una faceta partiendo el CSV del wire. <b>La UI manda los multi-valor como
    /// <c>?brand=Aurora,Barista</c></b> (<c>shop-api.client.ts:311</c>,
    /// <c>values.join(',')</c>), así que ésta es la convención, no una invención.
    /// </summary>
    /// <remarks>
    /// Antes el valor entraba entero como UN string y se comparaba por igualdad exacta
    /// contra la marca, así que "Aurora,Barista" no casaba con nada y el filtro devolvía
    /// CERO — filtrar por dos marcas daba menos que por una, sin error.
    /// </remarks>
    private static void AddFacet(IDictionary<string, IReadOnlyList<string>> facets, string field, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }
        var values = raw
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (values.Count > 0)
        {
            facets[field] = values;
        }
    }

    // ── 2. Product detail (PDP) ────────────────────────────────────
    // GET /api/shop/product/{id} → { product, variants, reviews, questions }
    // Interina (014-despiece-tienda, I4): la lectura genérica es GET api/lecturas/{vertical}/catalogo/{id} y …/catalogo/{id}/resenas.
    [HttpGet("product/{id}")]
    public async Task<IActionResult> Product(string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return BadRequest(new { error = "El id del producto es requerido." });
        }

        var detail = await _catalog.GetProductAsync(id, cancellationToken);
        if (detail is null)
        {
            return NotFound(new { error = $"Producto '{id}' no encontrado." });
        }

        var product = ToProductDto(detail.Product) with { Description = detail.Description, ImageUrls = detail.ImageUrls, Images = detail.ImageUrls ?? System.Array.Empty<string>() };
        var variants = detail.Variants.Select(v => new VariantDto(
            VariantId: v.VariantId,
            Name: v.Name,
            // La UI (storefront) lee variant.label para el chip de variantes y la
            // etiqueta del carrito; sin esto mostraba el slug crudo del variantId.
            // Label = Name legible ('16 GB RAM · 512 GB SSD'). Name queda por compat.
            Label: v.Name,
            Price: v.Price,
            PriceFormatted: _priceFormatter.Format(v.Price, v.Currency),
            Currency: v.Currency,
            Stock: v.Stock,
            InStock: v.Stock > 0)).ToList();
        var reviews = detail.Reviews.Select(r => new ReviewDto(
            Author: r.Author,
            Rating: r.Rating,
            Title: r.Title,
            Body: r.Body,
            Date: r.Date)).ToList();
        var questions = detail.Questions.Select(qa => new QuestionDto(
            Asker: qa.Asker,
            Author: qa.Asker,   // clave que lee la UI en la Q&A de la PDP
            Question: qa.Question,
            Answer: qa.Answer,
            Answered: qa.Answer is not null,
            Date: qa.Date)).ToList();

        // T10 Ola B: ¿este visitante puede reseñar? Lo decide el SERVIDOR, con el mismo gate
        // que aplica el POST — la UI no puede deducirlo y adivinarlo sería inventar.
        // Se emite el HECHO (puede o no puede), no el motivo: por qué no puede es cosa suya
        // y de nadie más. Sin sesión ni siquiera se miran las órdenes.
        var canReview = _gate.IsAuthenticated
            && _gate.CurrentMemberKey is Guid reviewerKey
            && await HasPurchasedAsync(reviewerKey, detail.Product.Id, cancellationToken).ConfigureAwait(false);

        return Ok(new ProductDetailResponse(
            Product: product,
            Variants: variants,
            Reviews: reviews,
            Questions: questions,
            CanReview: canReview));
    }

    // ── 2b. Product by SKU (tarjeta de producto) ───────────────────
    // GET /api/shop/products/sku/{sku} → Product (plano, NO envuelto)
    //
    // Existe porque el elemento Angular `product-card` pide EXACTAMENTE esta ruta
    // (product-card.ts: `/api/shop/products/sku/${sku}`) y no existía: cada tarjeta
    // montada disparaba un 404. No se reusa `product/{id}` porque aquel devuelve el
    // sobre `{product, variants, reviews, questions}` de la PDP y la tarjeta espera
    // un Product plano.
    //
    // Forma: la del contrato `Product` de `@synergos/contracts`, que es lo que la UI
    // lee (ADR 0083 — la UI es la fuente de verdad). Dos diferencias deliberadas
    // frente a `ProductDto`, y por eso NO se reusa aquel:
    //   · `sku` — `ProductDto` no lo tiene, y la tarjeta lo emite en el evento
    //     `sg:product:addToCart`.
    //   · `images` como OBJETOS `{src, alt}` — `ProductDto` los emite como `string[]`,
    //     y la tarjeta lee `images[0].src`/`images[0].alt`; con cadenas, `.src` es
    //     undefined y se pierde la imagen. No se toca `ProductDto` para no romper a
    //     search/PDP, que ya consumen el array de cadenas.
    // Interina (014-despiece-tienda, I4): la lectura genérica es GET api/lecturas/{vertical}/catalogo/{id}; la piden product-card y product-detail con /api/shop cableada.
    [HttpGet("products/sku/{sku}")]
    public async Task<IActionResult> ProductBySku(string sku, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sku))
        {
            return BadRequest(new { error = "El SKU del producto es requerido." });
        }

        var product = _shopQuery.GetProductBySku(sku);
        if (product is null)
        {
            return NotFound(new { error = $"Producto con SKU '{sku}' no encontrado." });
        }

        // El catálogo identifica por SKU (los ids de `search` ya son códigos tipo
        // "AUDIF-DIADEMA-001"), y `ProductSummary` no expone otro identificador, así que
        // `id` y `sku` coinciden. Se emiten los dos porque la tarjeta lee ambos.
        // T10 (ADR 0114): null cuando el producto no tiene reseñas, y se emite TAL CUAL.
        // Ojo con la letra pequeña, medida en vivo: el serializador NO omite la clave, manda
        // `"rating": null`. La UI queda igual de bien (su guarda es `count > 0`, y
        // `null?.count` no pasa), pero no es cierto que la propiedad desaparezca del JSON.
        // Lo que importa es que NO sea `{average:0,count:0}`: eso sí pintaría "0,0" en todo
        // el catálogo (ADR 0112).
        var proof = await _socialProof.GetAsync(product.Sku, cancellationToken).ConfigureAwait(false);

        return Ok(new ProductBySkuDto(
            Id: product.Sku,
            Sku: product.Sku,
            Name: product.Name,
            Price: product.Price,
            PriceFormatted: _priceFormatter.Format(product.Price, product.Currency),
            Currency: product.Currency,
            InStock: product.InStock,
            Url: product.Url,
            Category: product.CategoryName,
            Images: product.ImageUrl is null
                ? System.Array.Empty<ProductImageDto>()
                : new[] { new ProductImageDto(Src: product.ImageUrl, Alt: product.Name) },
            Rating: proof is null ? null : new ProductRatingDto(proof.Average, proof.Count)));
    }

    // ── 2b. Reseñas (T10 Ola B, ADR 0114) ──────────────────────────
    //
    // POST /api/shop/products/{sku}/reviews  { rating, title, body }
    //
    // Solo COMPRADOR VERIFICADO: hay que estar autenticado Y tener una orden PAGADA
    // que contenga ese SKU. Es la decisión del arquitecto al abrir T10, frente a
    // "cualquier miembro autenticado" (que da más volumen a cambio de reseñas de quien
    // no compró, y spam con solo registrarse).
    //
    // La identidad NUNCA sale del cuerpo: ni autor, ni memberKey, ni nombre. El body
    // trae SOLO la opinión. Un actorKey que viaja en el body es un IDOR con otro
    // nombre — la lección de T2, donde 8 guards daban 401 y los cuerpos seguían
    // leyendo `request.User`.
    //
    // NO hay cola de moderación, y es deliberado: sin una UI de moderador que la
    // vacíe sería capacidad sin consumidor — el defecto que esta misma ola documentó
    // en el botón y en el propio rating. El gate de compra es hoy la única barrera.
    // Criterio de reapertura: el día que las reseñas sean públicas y anónimas al
    // navegante, o que aparezca el primer abuso real.
    [HttpPost("products/{sku}/reviews")]
    public async Task<IActionResult> SubmitReview(
        string sku,
        [FromBody] SubmitReviewRequest? request,
        CancellationToken cancellationToken)
    {
        var (denied, actorKey) = RequireMember();
        if (denied is not null)
        {
            return denied;
        }

        if (string.IsNullOrWhiteSpace(sku))
        {
            return BadRequest(new { error = "El SKU del producto es requerido." });
        }
        if (request is null)
        {
            return BadRequest(new { error = "Cuerpo de la solicitud requerido." });
        }
        if (request.Rating is < 1 or > 5)
        {
            // Se valida AQUÍ además de en el seam: el seam lanza (es un fallo de
            // programación), pero un cliente mandando 7 merece un 400, no un 500.
            return BadRequest(new { error = "El rating va de 1 a 5." });
        }
        if (string.IsNullOrWhiteSpace(request.Body))
        {
            return BadRequest(new { error = "La reseña requiere un texto." });
        }

        var product = _shopQuery.GetProductBySku(sku);
        if (product is null)
        {
            return NotFound(new { error = $"Producto con SKU '{sku}' no encontrado." });
        }

        if (!await HasPurchasedAsync(actorKey, product.Sku, cancellationToken).ConfigureAwait(false))
        {
            return StatusCode(StatusCodes.Status403Forbidden,
                new { error = "Solo quien compró este producto puede reseñarlo." });
        }

        await _socialProof.UpsertReviewAsync(
            new CustomerReview(
                Sku: product.Sku,
                // Del GATE, no del body. Es además la clave de idempotencia: reenviar
                // EDITA la reseña de este comprador en vez de añadir otra.
                AuthorKey: actorKey,
                AuthorName: _gate.CurrentMemberDisplayName ?? "Comprador verificado",
                Rating: request.Rating,
                Title: (request.Title ?? string.Empty).Trim(),
                Body: request.Body.Trim(),
                // El día del SITIO: la reseña escrita a las 22:30 en Bogotá es de ese día, y con
                // el de UTC la tarjeta la fechaba al siguiente.
                Date: DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_reloj.GetUtcNow(), _zona).DateTime)),
            cancellationToken).ConfigureAwait(false);

        var proof = await _socialProof.GetAsync(product.Sku, cancellationToken).ConfigureAwait(false);
        return Ok(new { sku = product.Sku, rating = proof is null ? null : new ProductRatingDto(proof.Average, proof.Count) });
    }

    /// <summary>
    /// ¿Este miembro compró este SKU? Se exige orden <see cref="OrderStatus.Paid"/>: una
    /// Pending es un carrito a medio pagar, y con ella valdría reseñar sin haber pagado.
    /// </summary>
    private async Task<bool> HasPurchasedAsync(Guid memberKey, string sku, CancellationToken cancellationToken)
    {
        var orders = await _orders.GetOrdersByMemberAsync(memberKey, cancellationToken).ConfigureAwait(false);
        return orders.Any(o => o.Status == OrderStatus.Paid
            && o.Lines.Any(l => string.Equals(l.ProductId, sku, StringComparison.OrdinalIgnoreCase)));
    }

    // ── 3. Checkout ────────────────────────────────────────────────
    // POST /api/shop/checkout { items:[{productId,variantId,qty}], customer:{name,email} }
    //   → { orderRef, paymentSessionId, amount, currency }
    [HttpPost("checkout")]
    public async Task<IActionResult> Checkout(
        [FromBody] CheckoutRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return BadRequest(new { error = "Cuerpo de la solicitud requerido." });
        }
        if (request.Customer is null
            || string.IsNullOrWhiteSpace(request.Customer.Name)
            || string.IsNullOrWhiteSpace(request.Customer.Email))
        {
            return BadRequest(new { error = "El comprador (name + email) es requerido." });
        }
        if (request.Items is null || request.Items.Count == 0)
        {
            return BadRequest(new { error = "El carrito requiere al menos un producto." });
        }

        var items = request.Items
            .Select(i => new ShopCartItem(i.ProductId, i.VariantId, i.Qty))
            .ToList();

        // T2: con sesión, la identidad es SERVER-TRUSTED (gate → cookie): la orden
        // se liga al memberKey y se ignora el name/email del body (anti-tampering —
        // no se puede colocar una orden a nombre de otro). Sin sesión → invitado con
        // los datos del form, OwnerMemberKey null (guest checkout sigue abierto).
        // La DIRECCIÓN sí sale del cuerpo, y no es una excepción a lo de arriba: la identidad
        // se falsifica, un domicilio no — es de quien compra y no hay nada que suplantar.
        // `CustomerRequest` no la tenía, así que System.Text.Json la descartaba en silencio y
        // el checkout perdía lo único que el formulario EXIGE además del correo.
        var address = string.IsNullOrWhiteSpace(request.Customer.Address) ? null : request.Customer.Address.Trim();
        var city = string.IsNullOrWhiteSpace(request.Customer.City) ? null : request.Customer.City.Trim();

        var customer = _gate.IsAuthenticated && _gate.CurrentMemberKey is Guid memberKey
            ? new ShopCustomer(
                Name: _gate.CurrentMemberDisplayName ?? request.Customer.Name.Trim(),
                Email: _gate.CurrentMemberEmail ?? request.Customer.Email.Trim(),
                MemberKey: memberKey,
                Address: address,
                City: city)
            : new ShopCustomer(
                request.Customer.Name.Trim(),
                request.Customer.Email.Trim(),
                Address: address,
                City: city);

        ShopCheckoutResult result;
        try
        {
            result = await _orders.CheckoutAsync(items, customer, cancellationToken);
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

    // ── 4. Confirm ─────────────────────────────────────────────────
    // POST /api/shop/confirm { orderRef } → { status, orderNumber, items }
    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm(
        [FromBody] ConfirmRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.OrderRef))
        {
            return BadRequest(new { error = "orderRef es requerido." });
        }

        ShopConfirmationResult result;
        try
        {
            var shipTo = request.ShipTo is { } a && !string.IsNullOrWhiteSpace(a.Line1) && !string.IsNullOrWhiteSpace(a.City)
                ? new ShopShippingAddress(
                    a.Line1!.Trim(), a.Line2?.Trim(), a.City!.Trim(), a.Region?.Trim(),
                    a.PostalCode?.Trim(), a.Country?.Trim(), a.Contact?.Trim())
                : null;

            // Si el cuerpo no la trae, la de la orden — que es la que se capturó en el
            // checkout. La UI no reenvía la dirección al confirmar (manda sólo `orderRef`), y
            // sin este respaldo un motor que despacha rechaza la compra por un campo que el
            // comprador SÍ escribió, un paso antes.
            if (shipTo is null)
            {
                var placed = await _orders.GetOrderAsync(request.OrderRef.Trim(), cancellationToken);
                shipTo = placed?.ShipTo;
            }

            result = await _orders.ConfirmAsync(request.OrderRef.Trim(), shipTo, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return NotFound(new { error = ex.Motivo() });
        }
        catch (InvalidOperationException ex)
        {
            // Pago no capturable / hold de stock vencido — el cliente reintenta.
            return BadRequest(new { error = ex.Motivo() });
        }

        return Ok(new ConfirmResponse(
            Status: result.Status,
            OrderNumber: result.OrderNumber,
            OrderRef: result.OrderRef,
            Total: result.Total,
            TotalFormatted: _priceFormatter.Format(result.Total, result.Currency),
            Currency: result.Currency,
            Items: result.Lines.Select(ToOrderLineDto).ToList()));
    }

    // ── 5. Orders (historial) ──────────────────────────────────────
    // GET /api/shop/orders → { orders:[...] } — SOLO las del member logueado.
    // T2 (doc 25): guard-first. Antes tomaba ?customer=<email> y devolvía las
    // órdenes de CUALQUIER email (IDOR: email enumerable → historial ajeno). Ahora
    // la identidad viene de la sesión (server-trusted) y el filtro es por memberKey;
    // el ?customer= se ignora. Anónimo → 401.
    // Interina (014-despiece-tienda, I4): la lectura genérica es GET api/lecturas/{vertical}/pedidos.
    [HttpGet("orders")]
    public async Task<IActionResult> Orders(CancellationToken cancellationToken)
    {
        var (denied, actorKey) = RequireMember();
        if (denied is not null)
        {
            return denied;
        }

        var orders = await _orders.GetOrdersByMemberAsync(actorKey, cancellationToken);

        // El veredicto de devolución se pide por línea (#34). En secuencia y no en
        // paralelo: `IReturnService` serializa su almacén con un semáforo, así que
        // disparar N lecturas a la vez las encolaría igual y además dejaría el
        // orden de los efectos a merced del planificador.
        var dtos = new List<OrderDto>(orders.Count);
        foreach (var o in orders)
        {
            var items = new List<OrderLineDto>(o.Lines.Count);
            foreach (var line in o.Lines)
            {
                items.Add(await ToOrderLineDtoWithReturnAsync(o.OrderRef, line, cancellationToken));
            }
            dtos.Add(new OrderDto(
                OrderRef: o.OrderRef,
                OrderNumber: o.OrderNumber,
                Status: await EstadoQueVeElCompradorAsync(o, cancellationToken),
                CustomerName: o.CustomerName,
                CustomerEmail: o.CustomerEmail,
                Total: o.Total,
                TotalFormatted: _priceFormatter.Format(o.Total, o.Currency),
                Currency: o.Currency,
                Date: o.CreatedAt,
                CreatedAt: o.CreatedAt,
                Items: items));
        }

        return Ok(new OrdersResponse(Orders: dtos));
    }

    /// <summary>
    /// El estado que ve quien compró: el del pedido, salvo que su despacho ya avanzó, que entonces manda la etapa del
    /// seguimiento (<c>preparing</c>, <c>shipped</c> o <c>delivered</c>). Un pedido entregado decía «Pagado»
    /// (014-despiece-tienda); ahora dice lo mismo que la bandeja del personal.
    /// </summary>
    private async Task<string> EstadoQueVeElCompradorAsync(ShopOrder orden, CancellationToken ct)
    {
        if (orden.Status != OrderStatus.Paid) return orden.Status.ToString();
        var etapa = await PedidosDeLaTienda.EtapaAsync(_tracking, orden.OrderRef, ct);
        return etapa == StubOrderTrackingService.StagePaid ? orden.Status.ToString() : etapa;
    }

    // ── 6. Wishlist / listas (IUserCollection, seam genérico P11) ──
    // La lista de deseos es DATO PERSONAL: el dueño es SIEMPRE el member de la sesión,
    // nunca un parámetro. El `owner`/`Owner` que el cliente mande se ignora — igual que
    // `Orders` ignora `?customer=`. Anónimo → 401. (Cerró un IDOR: el email era enumerable
    // y se podían leer y MUTAR listas ajenas.)
    // GET  /api/shop/wishlist?collection=<nombre?>  → items de MI lista
    // GET  /api/shop/wishlist/collections           → resumen de MIS listas
    // POST /api/shop/wishlist { collection?, itemRef }  → agrega a MI lista (idempotente)
    // DELETE /api/shop/wishlist?collection=&itemRef=    → quita de MI lista
    // Interina (014-despiece-tienda, I4): la lectura genérica es GET api/lecturas/{vertical}/colecciones/{coleccion}.
    [HttpGet("wishlist")]
    public async Task<IActionResult> Wishlist(
        [FromQuery] string? collection,
        CancellationToken cancellationToken)
    {
        var (denied, owner) = RequireMemberEmail();
        if (denied is not null)
        {
            return denied;
        }

        var name = string.IsNullOrWhiteSpace(collection) ? DefaultCollection : collection.Trim();
        return Ok(await BuildWishlistAsync(owner, name, cancellationToken));
    }

    // Interina (014-despiece-tienda, I4): la lectura genérica es sin genérica: no la pide nadie.
    [HttpGet("wishlist/collections")]
    public async Task<IActionResult> WishlistCollections(CancellationToken cancellationToken)
    {
        var (denied, owner) = RequireMemberEmail();
        if (denied is not null)
        {
            return denied;
        }

        var summaries = await _collections.GetCollectionsAsync(owner, cancellationToken);
        return Ok(new CollectionsResponse(
            Owner: owner,
            Collections: summaries
                .Select(s => new CollectionSummaryDto(s.Collection, s.Count, s.UpdatedAt))
                .ToList()));
    }

    [HttpPost("wishlist")]
    public async Task<IActionResult> WishlistAdd(
        [FromBody] WishlistItemRequest? request,
        CancellationToken cancellationToken)
    {
        var (denied, owner) = RequireMemberEmail();
        if (denied is not null)
        {
            return denied;
        }

        // La UI manda `{ productId, action }` y este borde exigía `itemRef`: el POST
        // contestaba 400 SIEMPRE, y el cliente lo tapaba con una lista local optimista.
        // Quien guardaba un favorito lo veía guardado y no se guardaba nada.
        var itemRef = string.IsNullOrWhiteSpace(request?.ItemRef) ? request?.ProductId : request.ItemRef;
        if (request is null || string.IsNullOrWhiteSpace(itemRef))
        {
            return BadRequest(new { error = "itemRef (o productId) es requerido." });
        }

        var name = string.IsNullOrWhiteSpace(request.Collection) ? DefaultCollection : request.Collection.Trim();

        // `action: "remove"` llega por POST porque es lo que manda la UI; el DELETE de abajo
        // se conserva. Quitar por una puerta y no por la otra dejaba el corazón encendido
        // sobre un favorito que el servidor seguía teniendo.
        if (string.Equals(request.Action?.Trim(), "remove", StringComparison.OrdinalIgnoreCase))
        {
            await _collections.RemoveAsync(owner, name, itemRef.Trim(), cancellationToken);
        }
        else
        {
            await _collections.AddAsync(owner, name, itemRef.Trim(), cancellationToken);
        }

        // Se devuelve la LISTA entera y no el ítem suelto: es lo que la UI lee de vuelta
        // (`normalizeWishlist` busca `items`), y con un objeto suelto descartaba la respuesta
        // y volvía a su copia local.
        return Ok(await BuildWishlistAsync(owner, name, cancellationToken));
    }

    [HttpDelete("wishlist")]
    public async Task<IActionResult> WishlistRemove(
        [FromQuery] string? collection,
        [FromQuery] string? itemRef,
        CancellationToken cancellationToken)
    {
        var (denied, owner) = RequireMemberEmail();
        if (denied is not null)
        {
            return denied;
        }

        if (string.IsNullOrWhiteSpace(itemRef))
        {
            return BadRequest(new { error = "itemRef es requerido." });
        }

        var name = string.IsNullOrWhiteSpace(collection) ? DefaultCollection : collection.Trim();
        var removed = await _collections.RemoveAsync(owner, name, itemRef.Trim(), cancellationToken);
        return Ok(new { removed });
    }

    // ── 7. Tracking de la orden (IOrderTrackingService, seam genérico P4) ──
    // GET /api/shop/order/{orderRef}/tracking → etapas + fechas + etapa actual.
    // La orden alimenta el timeline al confirmar el pago (etapa "paid"); las
    // etapas siguientes las mueve el fulfillment/vendedor. Orden Pending →
    // timeline aún no iniciado (stages vacías, currentStage null).
    // Interina (014-despiece-tienda, I4): la lectura genérica es GET api/lecturas/{vertical}/pedidos/{referencia}/seguimiento.
    [HttpGet("order/{orderRef}/tracking")]
    public async Task<IActionResult> OrderTracking(string orderRef, CancellationToken cancellationToken)
    {
        var order = await _orders.GetOrderAsync(orderRef, cancellationToken);
        if (order is null)
        {
            return NotFound(new { error = "Orden no encontrada." });
        }
        if (DenyIfForeignMember(order) is { } forbidden)
        {
            return forbidden;
        }

        var timeline = await _tracking.GetTimelineAsync(order.OrderRef, cancellationToken);
        return Ok(new TrackingResponse(
            OrderRef: order.OrderRef,
            OrderNumber: order.OrderNumber,
            OrderStatus: order.Status.ToString(),
            CurrentStage: timeline?.CurrentStage,
            Stages: timeline?.Stages
                .Select(s => new TrackingStageDto(
                    s.Stage,
                    // `id` es la clave con la que la UI identifica la etapa; caía a la
                    // etiqueta, así que dos etapas con el mismo rótulo eran la misma.
                    Id: s.Stage,
                    Label: s.Label,
                    // done si ya se alcanzó; current si es la etapa activa; pending si no.
                    State: s.Reached ? "done" : (s.Stage == timeline.CurrentStage ? "current" : "pending"),
                    Date: s.ReachedAt,
                    Reached: s.Reached,
                    ReachedAt: s.ReachedAt,
                    Note: s.Note,
                    Description: s.Note))
                .ToList() ?? new List<TrackingStageDto>()));
    }

    // ── 8. Devoluciones / RMA (IReturnService) ────────────────────
    // POST /api/shop/order/{orderRef}/return { lineId, reason } → abre el RMA
    // GET  /api/shop/order/{orderRef}/return                    → RMAs de la orden
    // POST /api/shop/return/{rmaId}/advance { status, note? }   → mueve el RMA
    //      (aprobada/rechazada/recibida/reembolsada — reembolso vía PSP)
    [HttpPost("order/{orderRef}/return")]
    public async Task<IActionResult> RequestReturn(
        string orderRef,
        [FromBody] ReturnRequestBody? request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.LineId) || string.IsNullOrWhiteSpace(request.Reason))
        {
            return BadRequest(new { error = "lineId y reason son requeridos." });
        }

        var order = await _orders.GetOrderAsync(orderRef, cancellationToken);
        if (order is null)
        {
            return NotFound(new { error = "Orden no encontrada." });
        }
        if (DenyIfForeignMember(order) is { } forbidden)
        {
            return forbidden;
        }

        try
        {
            var rma = await _returns.RequestAsync(order.OrderRef, request.LineId.Trim(), request.Reason.Trim(), cancellationToken);
            return Ok(ToReturnDto(rma));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Motivo() });
        }
    }

    // Interina (014-despiece-tienda, I4): la lectura genérica es GET api/lecturas/{vertical}/pedidos/{referencia}/devoluciones.
    [HttpGet("order/{orderRef}/return")]
    public async Task<IActionResult> ReturnsForOrder(string orderRef, CancellationToken cancellationToken)
    {
        var order = await _orders.GetOrderAsync(orderRef, cancellationToken);
        if (order is null)
        {
            return NotFound(new { error = "Orden no encontrada." });
        }
        if (DenyIfForeignMember(order) is { } forbidden)
        {
            return forbidden;
        }

        var cases = await _returns.GetForOrderAsync(order.OrderRef, cancellationToken);
        return Ok(new ReturnsResponse(Returns: cases.Select(ToReturnDto).ToList()));
    }

    [HttpPost("return/{rmaId}/advance")]
    public async Task<IActionResult> AdvanceReturn(
        string rmaId,
        [FromBody] ReturnAdvanceBody? request,
        CancellationToken cancellationToken)
    {
        // Guard PRIMERO, antes de mirar el body: llegar a `refunded` dispara
        // IPaymentProvider.RefundAsync (StubReturnService:167). Este endpoint
        // no comprobaba NADA — ni sesión, ni rol, ni dueño — mientras sus dos
        // vecinos sí llaman DenyIfForeignMember. Con sólo el rmaId, un anónimo
        // podía llevar la devolución hasta el reembolso.
        if (RequireShopStaff() is { } notStaff)
        {
            return notStaff;
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Status))
        {
            return BadRequest(new { error = "status es requerido (approved|rejected|received|refunded)." });
        }
        if (!Enum.TryParse<ShopReturnStatus>(request.Status.Trim(), ignoreCase: true, out var target))
        {
            return BadRequest(new { error = $"Estado '{request.Status}' inválido." });
        }

        try
        {
            var rma = await _returns.AdvanceAsync(rmaId, target, request.Note, cancellationToken);
            return Ok(ToReturnDto(rma));
        }
        catch (ArgumentException ex)
        {
            return NotFound(new { error = ex.Motivo() });
        }
        catch (InvalidOperationException ex)
        {
            // Transición ilegal o reembolso no procesable.
            return BadRequest(new { error = ex.Motivo() });
        }
    }

    // ── 9. Mensajería comprador↔vendedor (IMessagingService, P7 v1) ──
    // POST /api/shop/messages { contextRef, from, to, body }  → inicia/retoma hilo
    // POST /api/shop/messages/{threadId}/reply { from, body } → responde
    // GET  /api/shop/messages/{threadId}                      → hilo completo
    // GET  /api/shop/messages?participant=<email>             → bandeja
    // Mensajería comprador↔vendedor. El REMITENTE es siempre el member de la sesión —
    // `from`/`participant` del cliente se ignoran. Antes se tomaban del body/query, así que
    // cualquiera podía ENVIAR como otro (suplantación) y LEER la bandeja y los hilos privados
    // de otro con solo su email. Estos cambios sólo endurecen: no hay flujo anónimo legítimo
    // para un hilo privado.
    [HttpPost("messages")]
    public async Task<IActionResult> StartThread(
        [FromBody] StartThreadRequest? request,
        CancellationToken cancellationToken)
    {
        var (denied, from) = RequireMemberEmail();
        if (denied is not null)
        {
            return denied;
        }

        if (request is null
            || string.IsNullOrWhiteSpace(request.ContextRef)
            || string.IsNullOrWhiteSpace(request.To)
            || string.IsNullOrWhiteSpace(request.Body))
        {
            return BadRequest(new { error = "contextRef, to y body son requeridos." });
        }

        var contexto = request.ContextRef.Trim();
        if (await MotivoParaNoAbrirAsync(contexto, cancellationToken) is { } motivo)
        {
            return BadRequest(new { error = motivo });
        }

        try
        {
            var thread = await _messaging.StartThreadAsync(
                contexto, from, request.To.Trim(), request.Body, cancellationToken);
            return Ok(ToThreadDto(thread));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Motivo() });
        }
    }

    [HttpPost("messages/{threadId}/reply")]
    public async Task<IActionResult> ReplyThread(
        string threadId,
        [FromBody] ReplyRequest? request,
        CancellationToken cancellationToken)
    {
        var (denied, from) = RequireMemberEmail();
        if (denied is not null)
        {
            return denied;
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Body))
        {
            return BadRequest(new { error = "body es requerido." });
        }

        // Sólo un participante del hilo puede responderlo: sin esto, conocer un threadId
        // bastaría para inyectar mensajes en una conversación ajena.
        var existing = await _messaging.GetThreadAsync(threadId, cancellationToken);
        if (existing is null)
        {
            return NotFound(new { error = "Hilo no encontrado." });
        }
        if (!IsParticipant(existing, from))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }
        if (CorrespondenciaDelExpediente.EsDeGobierno(existing.ContextRef))
        {
            return BadRequest(new { error = CorrespondenciaDelExpediente.NoSeEscribeDesdeOtraApp });
        }

        try
        {
            var thread = await _messaging.ReplyAsync(threadId, from, request.Body, cancellationToken);
            return Ok(ToThreadDto(thread));
        }
        catch (ArgumentException ex) when (string.Equals(ex.ParamName, "threadId", StringComparison.Ordinal))
        {
            return NotFound(new { error = ex.Motivo() });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Motivo() });
        }
    }

    // Interina (014-despiece-tienda, I4): la lectura genérica es sin genérica: no la pide nadie, y la bandeja genérica trae los mensajes de cada hilo.
    [HttpGet("messages/{threadId}")]
    public async Task<IActionResult> GetThread(string threadId, CancellationToken cancellationToken)
    {
        var (denied, me) = RequireMemberEmail();
        if (denied is not null)
        {
            return denied;
        }

        var thread = await _messaging.GetThreadAsync(threadId, cancellationToken);
        if (thread is null)
        {
            return NotFound(new { error = "Hilo no encontrado." });
        }
        // No basta con estar logueado: hay que ser PARTE del hilo. 404 (no 403) para no
        // confirmarle a un tercero que el hilo existe.
        if (!IsParticipant(thread, me))
        {
            return NotFound(new { error = "Hilo no encontrado." });
        }
        return Ok(ToThreadDto(thread));
    }

    // Interina (014-despiece-tienda, I4): la lectura genérica es GET api/lecturas/{vertical}/mensajes.
    [HttpGet("messages")]
    public async Task<IActionResult> Inbox(CancellationToken cancellationToken)
    {
        var (denied, participant) = RequireMemberEmail();
        if (denied is not null)
        {
            return denied;
        }

        var threads = await _messaging.GetInboxAsync(participant, cancellationToken);
        return Ok(new InboxResponse(Threads: threads
            .Select(t => new ThreadSummaryDto(
                ThreadId: t.ThreadId,
                ContextRef: t.ContextRef,
                Participants: t.Participants,
                LastMessagePreview: t.LastMessagePreview,
                LastMessageAt: t.LastMessageAt,
                MessageCount: t.MessageCount))
            .ToList()));
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static ProductDto ConFotoDeTarjeta(ProductDto p)
    {
        var foto = ImagenesDeLasApps.Tarjeta(p.ImageUrl);
        return p with { ImageUrl = foto, Images = foto is null ? System.Array.Empty<string>() : new[] { foto } };
    }

    private ProductDto ToProductDto(CatalogProductSummary p) => new(
        Id: p.Id,
        Name: p.Name,
        // `title` y `amount` son las claves canónicas que lee la UI; `name`/`price` se
        // conservan. Funcionaba por el `??` del normalizador, y un fallback no es el
        // arreglo (ADR 0083).
        Title: p.Name,
        Amount: p.Price,
        Price: p.Price,
        PriceFormatted: _priceFormatter.Format(p.Price, p.Currency),
        Currency: p.Currency,
        Brand: p.Brand,
        Category: p.Category,
        ImageUrl: p.ImageUrl,
        Rating: p.Rating,
        ReviewCount: p.ReviewCount,
        Stock: p.Stock,
        InStock: p.Stock > 0,
        Description: null,
        ImageUrls: null,
        // La UI lee product.images (array). Emitimos ImageUrl como array de 1 (o vacío
        // → la card cae al monograma). Contrato alineado (UI = fuente de verdad).
        Images: p.ImageUrl is null ? System.Array.Empty<string>() : new[] { p.ImageUrl });

    /// <summary>
    /// La lista de deseos con los ítems que la UI SÍ puede leer.
    /// </summary>
    /// <remarks>
    /// <para>El seam guarda una referencia opaca y nada más, así que el DTO salía con
    /// <c>itemRef</c>/<c>owner</c>/<c>collection</c> y la UI —que lee <c>productId</c> y
    /// <c>title</c>— descartaba cada fila. El resultado no era un error: era una lista de
    /// favoritos VACÍA, con el servidor lleno.</para>
    ///
    /// <para>El nombre y el precio se resuelven con <see cref="IShopQuery"/>, que es el mismo
    /// seam con el que la tarjeta de producto pinta ese SKU — así el favorito y la tarjeta no
    /// pueden decir cosas distintas del mismo producto. Un ítem que el catálogo ya no conoce
    /// conserva su referencia como título: dejarlo sin título lo haría desaparecer de la
    /// pantalla, que es justo el defecto que esto cierra.</para>
    /// </remarks>
    private async Task<WishlistResponse> BuildWishlistAsync(
        string owner,
        string collection,
        CancellationToken cancellationToken)
    {
        var items = await _collections.GetAsync(owner, collection, cancellationToken);
        return new WishlistResponse(
            Owner: owner,
            Collection: collection,
            Items: items.Select(ToCollectionItemDto).ToList());
    }

    private CollectionItemDto ToCollectionItemDto(UserCollectionItem i)
    {
        var product = _shopQuery.GetProductBySku(i.ItemRef);
        return new CollectionItemDto(
            Owner: i.Owner,
            Collection: i.Collection,
            ItemRef: i.ItemRef,
            AddedAt: i.AddedAt,
            // Claves que lee la UI (ADR 0083). `productId` es la referencia guardada: en este
            // dominio el ítem de una lista de deseos ES el SKU del producto.
            ProductId: i.ItemRef,
            Title: product?.Name ?? i.ItemRef,
            Amount: product?.Price ?? 0m,
            AmountFormatted: product is null ? null : _priceFormatter.Format(product.Price, product.Currency),
            Currency: product?.Currency,
            Image: ImagenesDeLasApps.Tarjeta(product?.ImageUrl));
    }

    private ReturnDto ToReturnDto(ShopReturnCase c) => new(
        ClaimId: c.RmaId,   // clave que lee la UI
        RmaId: c.RmaId,
        OrderRef: c.OrderRef,
        LineRef: c.LineRef,
        ProductName: c.ProductName,
        Quantity: c.Quantity,
        RefundAmount: c.RefundAmount,
        RefundAmountFormatted: _priceFormatter.Format(c.RefundAmount, c.Currency),
        Currency: c.Currency,
        Reason: c.Reason,
        Status: MapReturnStatusToUi(c.Status),
        RequestedAt: c.RequestedAt,
        UpdatedAt: c.UpdatedAt,
        Note: c.Note,
        Estado: c.Status.ToString());

    // Vocabulario del estado del RMA al que lee la UI (ES). El ciclo interno
    // (Requested→Approved/Received→Refunded, o Rejected terminal) se colapsa a 3.
    private static string MapReturnStatusToUi(ShopReturnStatus s) => s switch
    {
        ShopReturnStatus.Requested => "abierto",
        ShopReturnStatus.Approved or ShopReturnStatus.Received => "en-revision",
        ShopReturnStatus.Refunded => "resuelto",
        // `rechazado` está en el vocabulario de la UI desde siempre y acá se colapsaba a
        // `resuelto`: a quien le negaron la devolución la pantalla le decía que su reclamo
        // quedó atendido. Dos finales distintos con el mismo rótulo, y el peor de los dos
        // disfrazado del bueno.
        ShopReturnStatus.Rejected => "rechazado",
        _ => "abierto",
    };

    /// <summary>
    /// Si <paramref name="email"/> es participante del hilo. Comparación case-insensitive
    /// porque el email es la identidad y no distingue mayúsculas.
    /// </summary>
    private static bool IsParticipant(MessageThread thread, string email) =>
        thread.Participants.Any(p => string.Equals(p, email, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Por qué la tienda no abre un hilo con ese contexto, o <c>null</c> si lo abre. Sólo los de su dominio: un
    /// producto, o un pedido de quien escribe (por la clave de su dueño, como el resto de la tienda) o del personal de
    /// la tienda. Nunca el de un expediente de Gobierno ni el de otra app.
    /// </summary>
    private async Task<string?> MotivoParaNoAbrirAsync(string contexto, CancellationToken cancellationToken)
    {
        if (CorrespondenciaDelExpediente.EsDeGobierno(contexto))
        {
            return CorrespondenciaDelExpediente.NoSeEscribeDesdeOtraApp;
        }

        if (ContextoDeMensajesDeLaTienda.PedidoDe(contexto) is { } referencia)
        {
            var pedido = await _orders.GetOrderAsync(referencia, cancellationToken);
            var esSuyo = pedido is not null
                && ((pedido.OwnerMemberKey is Guid dueno && dueno == _gate.CurrentMemberKey) || _gate.HasAnyRole(Personal));
            return esSuyo ? null : "Ese pedido no está entre los tuyos.";
        }

        return ContextoDeMensajesDeLaTienda.EsDeUnProducto(contexto)
            ? null
            : "Un mensaje de la tienda es sobre un producto o sobre un pedido tuyo.";
    }

    private static ThreadDto ToThreadDto(MessageThread t) => new(
        ThreadId: t.ThreadId,
        ContextRef: t.ContextRef,
        Participants: t.Participants,
        Messages: t.Messages.Select(m => new ThreadMessageDto(m.MessageId, m.From, m.Body, m.SentAt)).ToList(),
        CreatedAt: t.CreatedAt,
        LastMessageAt: t.LastMessageAt);

    private OrderLineDto ToOrderLineDto(ShopOrderLine l) => new(
        ProductId: l.ProductId,
        VariantId: l.VariantId,
        Title: l.ProductName,   // clave que lee la UI (confirm + historial)
        Qty: l.Quantity,
        Amount: l.LineTotal,
        ProductName: l.ProductName,
        Quantity: l.Quantity,
        UnitPrice: l.UnitPrice,
        UnitPriceFormatted: _priceFormatter.Format(l.UnitPrice, l.Currency),
        LineTotal: l.LineTotal,
        LineTotalFormatted: _priceFormatter.Format(l.LineTotal, l.Currency),
        Currency: l.Currency);

    /// <summary>
    /// La línea del historial, con el veredicto de devolución del servidor (#34).
    /// </summary>
    /// <remarks>
    /// El default de <c>CanReturn</c> es <c>false</c>, así que los demás sitios que
    /// emiten líneas —el confirm, por ejemplo— siguen diciendo la verdad sin
    /// tocarlos: en el acuse de compra no se puede devolver nada todavía.
    /// </remarks>
    private async Task<OrderLineDto> ToOrderLineDtoWithReturnAsync(
        string orderRef,
        ShopOrderLine l,
        CancellationToken cancellationToken)
    {
        var lineId = string.IsNullOrWhiteSpace(l.VariantId) ? l.ProductId : $"{l.ProductId}/{l.VariantId}";
        var block = await _returns.CanRequestAsync(orderRef, lineId, cancellationToken);
        return ToOrderLineDto(l) with
        {
            CanReturn = block == ShopReturnBlock.None,
            // `None` no viaja: un motivo cuando NO hay motivo invita a pintarlo.
            ReturnBlock = block == ShopReturnBlock.None ? null : ToReturnBlockKey(block),
        };
    }

    /// <summary>
    /// El motivo en el vocabulario del contrato — `kebab-case`, como el resto de
    /// claves que lee la UI. El nombre del enum de C# no es un contrato.
    /// </summary>
    private static string ToReturnBlockKey(ShopReturnBlock block) => block switch
    {
        ShopReturnBlock.OrderNotFound => "order-not-found",
        ShopReturnBlock.OrderNotPaid => "order-not-paid",
        ShopReturnBlock.LineNotInOrder => "line-not-in-order",
        ShopReturnBlock.AlreadyOpen => "already-open",
        _ => "none",
    };

    // ── Request DTOs (binding del módulo storefront) ────────────────

    /// <summary>POST /api/shop/checkout — líneas del carrito + comprador.</summary>
    public sealed record CheckoutRequest(
        IReadOnlyList<CartItemRequest>? Items,
        CustomerRequest? Customer);

    /// <summary>Una línea del carrito en el payload.</summary>
    public sealed record CartItemRequest(string ProductId, string? VariantId, int Qty);

    /// <summary>El comprador en el payload del checkout.</summary>
    /// <param name="Address">
    /// A dónde se despacha. <b>La UI la manda desde siempre y este record no la tenía</b>:
    /// System.Text.Json descarta lo que no mapea sin decir nada, así que el domicilio que el
    /// formulario OBLIGA a escribir moría en el borde. Con <c>Tienda:Mode=Bff</c> eso no es
    /// cosmético: el confirm del orquestador exige dirección y ciudad, y sin ellas la compra
    /// se rechaza — con el cliente degradando a un acuse inventado, o sea diciéndole al
    /// comprador «pedido confirmado» sobre una compra que no se cerró.
    /// </param>
    public sealed record CustomerRequest(
        string Name,
        string Email,
        string? Address = null,
        string? City = null);

    /// <summary>POST /api/shop/confirm — la orden a capturar/confirmar.</summary>
    /// <param name="ShipTo">
    /// A dónde despachar. <b>Opcional y aditivo</b> (HU #24): el motor en proceso lo ignora
    /// —confirma capturando y nada más—, así que la UI de hoy sigue funcionando sin mandarlo.
    /// Un motor que además despacha lo exige, y sin él rechaza con el motivo puesto.
    /// </param>
    public sealed record ConfirmRequest(string OrderRef, ShipToDto? ShipTo = null);

    /// <summary>La dirección de entrega tal como llega del formulario.</summary>
    public sealed record ShipToDto(
        string? Line1, string? Line2, string? City, string? Region,
        string? PostalCode, string? Country, string? Contact);

    // ── Response DTOs (JSON estable para la UI) ─────────────────────

    /// <summary>Producto enriquecido con precio es-CO; Description/ImageUrls solo en PDP.</summary>
    public sealed record ProductDto(
        string Id,
        string Name,
        string Title,
        decimal Amount,
        decimal Price,
        string PriceFormatted,
        string Currency,
        string Brand,
        string Category,
        string? ImageUrl,
        double Rating,
        int ReviewCount,
        int Stock,
        bool InStock,
        string? Description,
        IReadOnlyList<string>? ImageUrls,
        IReadOnlyList<string> Images);

    /// <summary>
    /// Producto PLANO para <c>GET products/sku/{sku}</c>, con la forma del contrato
    /// <c>Product</c> de <c>@synergos/contracts</c> que lee el elemento
    /// <c>product-card</c>. Deliberadamente distinto de <see cref="ProductDto"/>:
    /// aquel no lleva <c>sku</c> y emite <c>images</c> como <c>string[]</c>.
    /// </summary>
    public sealed record ProductBySkuDto(
        string Id,
        string Sku,
        string Name,
        decimal Price,
        string PriceFormatted,
        string Currency,
        bool InStock,
        string? Url,
        string? Category,
        IReadOnlyList<ProductImageDto> Images,
        ProductRatingDto? Rating);

    /// <summary>Imagen del producto. La tarjeta lee <c>images[0].src</c> y <c>images[0].alt</c>.</summary>
    public sealed record ProductImageDto(string Src, string? Alt);

    /// <summary>
    /// Prueba social del producto (T10, ADR 0114). Calca <c>Product.rating?: {average, count}</c>
    /// de <c>@synergos/contracts</c> — la UI es la fuente de verdad de la clave (ADR 0083).
    /// </summary>
    /// <remarks>
    /// Es NULLABLE en <see cref="ProductBySkuDto"/> a propósito: sin reseñas viaja como
    /// <c>"rating": null</c> (el serializador no omite la clave — comprobado en vivo, no
    /// asumido) y la tarjeta no pinta estrella. Lo prohibido es un objeto con ceros: sería un
    /// producto valorado con la peor nota (ADR 0112).
    /// </remarks>
    public sealed record ProductRatingDto(double Average, int Count);

    /// <summary>
    /// Cuerpo de <c>POST products/{sku}/reviews</c>: SOLO la opinión.
    /// </summary>
    /// <remarks>
    /// <b>No lleva autor, ni memberKey, ni nombre — y no es un olvido.</b> La identidad sale
    /// del gate de miembros; si viajara aquí, cualquiera podría reseñar a nombre de otro. Es
    /// el mismo criterio con el que el checkout ignora el name/email del body cuando hay
    /// sesión (T2).
    /// </remarks>
    public sealed record SubmitReviewRequest(int Rating, string? Title, string Body);

    public sealed record FacetDto(string Key, string Label, IReadOnlyList<FacetValueDto> Values, string Kind = "MultiSelect");

    public sealed record FacetValueDto(string Value, int Count, string? Label = null);

    public sealed record SearchResponse(
        IReadOnlyList<ProductDto> Products,
        IReadOnlyList<FacetDto> Facets,
        int Total);

    public sealed record VariantDto(
        string VariantId,
        string Name,
        string Label,
        decimal Price,
        string PriceFormatted,
        string Currency,
        int Stock,
        bool InStock);

    public sealed record ReviewDto(string Author, int Rating, string Title, string Body, DateOnly Date);

    // La UI lee `author` (sin fallback a asker) → sin él la Q&A muestra "Comprador".
    public sealed record QuestionDto(string Asker, string Author, string Question, string? Answer, bool Answered, DateOnly Date);

    /// <param name="CanReview">
    /// Si este visitante puede dejar una reseña (T10 Ola B): autenticado Y con una orden
    /// pagada de este producto. Lo decide el servidor con el MISMO gate que aplica el POST,
    /// así que la UI no tiene que adivinarlo ni ofrecer un formulario que va a rebotar.
    /// Es el HECHO, no el motivo: por qué alguien no puede reseñar es asunto suyo, y detallarlo
    /// convertiría este campo en un oráculo de qué ha comprado quién.
    /// </param>
    public sealed record ProductDetailResponse(
        ProductDto Product,
        IReadOnlyList<VariantDto> Variants,
        IReadOnlyList<ReviewDto> Reviews,
        IReadOnlyList<QuestionDto> Questions,
        bool CanReview);

    public sealed record CheckoutResponse(
        string OrderRef,
        string PaymentSessionId,
        decimal Amount,
        string AmountFormatted,
        string Currency);

    public sealed record OrderLineDto(
        string ProductId,
        string? VariantId,
        // Claves canónicas que lee la UI (ADR 0083): title/qty/amount. Sin ellas
        // el confirm filtra la línea (item sin title → null) y el historial la pinta
        // con título vacío, qty=1 y monto=0. ProductName/Quantity/LineTotal se conservan.
        string Title,
        int Qty,
        decimal Amount,
        string ProductName,
        int Quantity,
        decimal UnitPrice,
        string UnitPriceFormatted,
        decimal LineTotal,
        string LineTotalFormatted,
        string Currency,
        // Lo decide el SERVIDOR con el mismo gate que aplica el POST (#34), igual
        // que `ProductDetail.canReview`. La UI lo deducía y su copia se desvió
        // hasta pedir estados que este dominio no emite (#33).
        bool CanReturn = false,
        // Por qué no, cuando no. Sin esto la UI tendría que adivinar el motivo,
        // que es el mismo error con otra forma.
        string? ReturnBlock = null);

    public sealed record ConfirmResponse(
        string Status,
        string OrderNumber,
        string OrderRef,
        decimal Total,
        string TotalFormatted,
        string Currency,
        IReadOnlyList<OrderLineDto> Items);

    public sealed record OrderDto(
        string OrderRef,
        string OrderNumber,
        string Status,
        string CustomerName,
        string CustomerEmail,
        decimal Total,
        string TotalFormatted,
        string Currency,
        // `date` es la clave que lee la UI en el historial (normalizeOrders). CreatedAt
        // se conserva para consumers previos; ambas portan el mismo instante.
        DateTimeOffset Date,
        DateTimeOffset CreatedAt,
        IReadOnlyList<OrderLineDto> Items);

    public sealed record OrdersResponse(IReadOnlyList<OrderDto> Orders);

    // ── OLA 1 Tienda T0 — wishlist / tracking / devoluciones / mensajes ──

    /// <summary>POST /api/shop/wishlist — agregar un ítem a una lista del usuario.</summary>
    /// <remarks>
    /// <c>Owner</c> se conserva por compatibilidad del contrato UI pero el servidor lo IGNORA:
    /// el dueño es el member de la sesión (ver <c>WishlistAdd</c>). Mismo trato que Orders da a
    /// <c>Customer</c>.
    /// </remarks>
    /// <param name="ItemRef">
    /// El ítem a guardar. Anulable a propósito: la UI manda <paramref name="ProductId"/> y no esta clave, y con
    /// <c>[ApiController]</c> un <c>string</c> no anulable es OBLIGATORIO, así que el modelo contestaba 400 («The ItemRef
    /// field is required») antes de llegar al controller. Guardar un favorito fallaba siempre; las pruebas llamaban al
    /// método directo, con <c>ItemRef: null!</c>, y no lo veían (014-despiece-tienda, hallado en vivo en I4).
    /// </param>
    /// <param name="ProductId">
    /// Alias de <paramref name="ItemRef"/>: es la clave con la que la UI manda el producto.
    /// </param>
    /// <param name="Action">
    /// <c>add</c> (default) o <c>remove</c>. La UI quita favoritos por POST; el
    /// <c>DELETE</c> se conserva.
    /// </param>
    public sealed record WishlistItemRequest(
        string? Owner,
        string? Collection,
        string? ItemRef,
        string? ProductId = null,
        string? Action = null);

    public sealed record CollectionItemDto(
        string Owner,
        string Collection,
        string ItemRef,
        DateTimeOffset AddedAt,
        // Lo que la UI lee de un favorito. Sin `productId` + `title` la fila se descarta
        // entera; el resto es lo que hace que la tarjeta se pinte con algo más que el SKU.
        string? ProductId = null,
        string? Title = null,
        decimal Amount = 0m,
        string? AmountFormatted = null,
        string? Currency = null,
        string? Image = null);

    public sealed record WishlistResponse(
        string Owner,
        string Collection,
        IReadOnlyList<CollectionItemDto> Items);

    public sealed record CollectionSummaryDto(string Collection, int Count, DateTimeOffset UpdatedAt);

    public sealed record CollectionsResponse(
        string Owner,
        IReadOnlyList<CollectionSummaryDto> Collections);

    public sealed record TrackingStageDto(
        string Stage,
        string Id,
        string Label,
        // `state` (done|current|pending) y `date` son lo que lee la UI (normalizeTracking);
        // se derivan de Reached + CurrentStage. Reached/ReachedAt se conservan.
        string State,
        DateTimeOffset? Date,
        bool Reached,
        DateTimeOffset? ReachedAt,
        string? Note,
        // `description` es lo que pinta el seguimiento del comprador (normalizeTracking): la nota de la etapa, que al
        // enviar es la guía (013-seller-operaciones, R12). `note` se conserva.
        string? Description = null);

    /// <summary>Timeline de la orden; stages vacías + currentStage null = tracking aún no iniciado (orden Pending).</summary>
    public sealed record TrackingResponse(
        string OrderRef,
        string OrderNumber,
        string OrderStatus,
        string? CurrentStage,
        IReadOnlyList<TrackingStageDto> Stages);

    /// <summary>POST /api/shop/order/{ref}/return — abrir un RMA sobre una línea.</summary>
    public sealed record ReturnRequestBody(string LineId, string Reason);

    /// <summary>POST /api/shop/return/{rmaId}/advance — mover el RMA de estado.</summary>
    public sealed record ReturnAdvanceBody(string Status, string? Note);

    public sealed record ReturnDto(
        // La UI lee `claimId` (?? id) y `status` en vocabulario ES {abierto,en-revision,
        // resuelto}. RmaId se conserva; Status porta el valor ES-mapeado.
        string ClaimId,
        string RmaId,
        string OrderRef,
        string LineRef,
        string ProductName,
        int Quantity,
        decimal RefundAmount,
        string RefundAmountFormatted,
        string Currency,
        string Reason,
        string Status,
        DateTimeOffset RequestedAt,
        DateTimeOffset UpdatedAt,
        string? Note,
        // `estado` es el EXACTO (Requested, Approved, Received, Refunded, Rejected): lo que el personal necesita para
        // saber qué sigue (013-seller-operaciones, T024). `status` sigue siendo el rótulo del comprador.
        string? Estado = null);

    public sealed record ReturnsResponse(IReadOnlyList<ReturnDto> Returns);

    /// <summary>POST /api/shop/messages — iniciar (o retomar) el hilo del contexto.</summary>
    // From se conserva por compatibilidad pero el servidor lo IGNORA: el remitente es el member
    // de la sesión (anti-suplantación). Ver StartThread.
    public sealed record StartThreadRequest(string ContextRef, string? From, string To, string Body);

    /// <summary>POST /api/shop/messages/{threadId}/reply — responder en el hilo.</summary>
    // From se conserva por compatibilidad y el servidor lo IGNORA, como en StartThreadRequest: el remitente es el member
    // de la sesión. Anulable a propósito: con [ApiController] un string no anulable es OBLIGATORIO, y la consola manda
    // sólo `{ body }`, así que responder contestaba 400 siempre (014-despiece-tienda, hallado en vivo en I4).
    public sealed record ReplyRequest(string? From, string Body);

    public sealed record ThreadMessageDto(string MessageId, string From, string Body, DateTimeOffset SentAt);

    public sealed record ThreadDto(
        string ThreadId,
        string ContextRef,
        IReadOnlyList<string> Participants,
        IReadOnlyList<ThreadMessageDto> Messages,
        DateTimeOffset CreatedAt,
        DateTimeOffset LastMessageAt);

    public sealed record ThreadSummaryDto(
        string ThreadId,
        string ContextRef,
        IReadOnlyList<string> Participants,
        string LastMessagePreview,
        DateTimeOffset LastMessageAt,
        int MessageCount);

    public sealed record InboxResponse(IReadOnlyList<ThreadSummaryDto> Threads);
}
