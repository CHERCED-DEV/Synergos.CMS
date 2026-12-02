using Microsoft.Extensions.Options;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Services.Catalog;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Web;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>Un servicio de Booking: una ficha (<c>productPage</c>) de su sección, como la lee el listado de esa sección.</summary>
/// <param name="Orden">La posición en el árbol, que es el orden en que el editor dejó los servicios.</param>
public sealed record ServicioDeBooking(
    string Id,
    string Nombre,
    string? Categoria,
    string? Detalle,
    decimal? Precio,
    string? Imagen,
    IReadOnlyList<string> Imagenes,
    string Descripcion,
    string Url,
    int Orden);

/// <summary>
/// Los servicios de Booking en las lecturas genéricas (D-VERT-3, tanda 2): <c>api/lecturas/booking/…</c> lista las fichas
/// de la sección de Booking, en el orden del árbol.
/// </summary>
/// <remarks>
/// <para><b>Las mismas reglas que el listado de la sección</b> (<see cref="Listados.FichasDeLaSeccion"/>): el nombre, la
/// categoría que da la carpeta, el detalle, y el precio sólo si <see cref="PrecioAutorado"/> lo da por inequívoco —un
/// texto como «desde» o «a convenir» sale sin precio, no con un cero—. La moneda es la del catálogo.</para>
///
/// <para><b>De qué sección</b>: la del <c>siteRoot</c> cuya marca dice <c>Synergos:Catalog:Scopes:Servicios</c>, con la
/// misma búsqueda que la tienda (<c>productPage</c> lo comparten Tienda, Booking y Propiedades: sin acotar, se mezclarían).
/// Sin esa clave no se sirve nada, como en la tienda: fallar cerrado.</para>
/// </remarks>
public static class CatalogoDeBooking
{
    /// <summary>La clave de Booking en <c>api/lecturas/{vertical}</c>.</summary>
    public const string Vertical = "booking";

    /// <summary>La clave de <c>Synergos:Catalog:Scopes</c> con la marca de la sección de servicios.</summary>
    public const string Ambito = "Servicios";

    /// <summary>El campo de la faceta de categoría.</summary>
    public const string CampoCategoria = "categoria";

    private const string Moneda = "COP";

    /// <summary>Los servicios como lectura genérica.</summary>
    public static ILecturaDelCatalogo Lectura(ICatalogSource<ServicioDeBooking> fuente, CatalogSettings ajustes, IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(ajustes);
        ArgumentNullException.ThrowIfNull(precios);
        return new LecturaDelCatalogo<ServicioDeBooking>(
            Vertical,
            fuente,
            new InMemoryCatalogIndex<ServicioDeBooking>(Descriptor, ajustes),
            Proyeccion(precios),
            ajustes.MaxTake);
    }

    /// <summary>Se busca por nombre, categoría y detalle, se refina por categoría y se ordena como en el árbol.</summary>
    internal static CatalogDescriptor<ServicioDeBooking> Descriptor { get; } = new(
        idOf: s => s.Id,
        searchFields: new[]
        {
            new CatalogSearchField<ServicioDeBooking>(5, s => s.Nombre),
            new CatalogSearchField<ServicioDeBooking>(3, s => s.Categoria),
            new CatalogSearchField<ServicioDeBooking>(2, s => s.Detalle),
        },
        defaultOrder: servicios => servicios.OrderBy(s => s.Orden),
        filters: new CatalogFilter<ServicioDeBooking>[]
        {
            new CatalogTermFilter<ServicioDeBooking>(
                CampoCategoria, "Categoría", s => string.IsNullOrWhiteSpace(s.Categoria) ? [] : new[] { s.Categoria }),
        });

    /// <summary>Un servicio en la forma neutra: su categoría, su detalle, su página y su precio si es inequívoco.</summary>
    internal static ProyeccionDelCatalogo<ServicioDeBooking> Proyeccion(IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(precios);
        return new ProyeccionDelCatalogo<ServicioDeBooking>(
            Id: s => s.Id,
            Elemento: s => Elemento(s, precios),
            Ficha: s => new FichaDelCatalogo(Elemento(s, precios), s.Descripcion, s.Imagenes, [], []));
    }

    private static ElementoDelCatalogo Elemento(ServicioDeBooking s, IPriceFormatter precios)
    {
        var atributos = new Dictionary<string, string>(StringComparer.Ordinal) { ["url"] = s.Url };
        if (!string.IsNullOrWhiteSpace(s.Categoria))
        {
            atributos[CampoCategoria] = s.Categoria.Trim();
        }
        if (!string.IsNullOrWhiteSpace(s.Detalle))
        {
            atributos["detalle"] = s.Detalle.Trim();
        }

        return new ElementoDelCatalogo(
            Id: s.Id,
            Titulo: s.Nombre,
            Imagen: s.Imagen,
            Precio: s.Precio is > 0m and var monto ? new Precio(monto, Moneda, precios.Format(monto, Moneda)) : null,
            PrecioAntes: null,
            Calificacion: null,
            Disponibles: null,
            Atributos: atributos);
    }
}

/// <summary>
/// Las fichas de la sección de servicios, del contenido publicado: <see cref="CatalogoDeBooking"/> las lista.
/// </summary>
public sealed class UmbracoServiciosDeBookingSource : ICatalogSource<ServicioDeBooking>
{
    private const string CategoriaAlias = "productCategoryPage";

    private readonly IUmbracoContextAccessor _contexto;
    private readonly IOptionsMonitor<CatalogSettings> _ajustes;
    private readonly IVariationContextAccessor _variacion;
    private readonly ILogger<UmbracoServiciosDeBookingSource> _logger;

    /// <summary>La fuente sobre el contenido publicado.</summary>
    public UmbracoServiciosDeBookingSource(
        IUmbracoContextAccessor contexto,
        IOptionsMonitor<CatalogSettings> ajustes,
        IVariationContextAccessor variacion,
        ILogger<UmbracoServiciosDeBookingSource> logger)
    {
        _contexto = contexto;
        _ajustes = ajustes;
        _variacion = variacion;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ServicioDeBooking>> GetAllAsync(string? scope = null, CancellationToken cancellationToken = default)
    {
        if (!_contexto.TryGetUmbracoContext(out var contexto) || contexto.Content is null)
        {
            return Task.FromResult<IReadOnlyList<ServicioDeBooking>>([]);
        }

        if (!_ajustes.CurrentValue.Scopes.TryGetValue(CatalogoDeBooking.Ambito, out var marca) || string.IsNullOrWhiteSpace(marca))
        {
            _logger.LogError(
                "UmbracoServiciosDeBookingSource: falta Synergos:Catalog:Scopes:{Ambito}. NO se sirven servicios: sin acotar, " +
                "productPage lo comparten Tienda, Booking y Propiedades.", CatalogoDeBooking.Ambito);
            return Task.FromResult<IReadOnlyList<ServicioDeBooking>>([]);
        }

        if (UmbracoProductCatalogSource.BuscarTienda(contexto.Content, marca.Trim(), _variacion) is not { } seccion)
        {
            _logger.LogError("UmbracoServiciosDeBookingSource: no existe un siteRoot con brandKey '{Marca}'.", marca);
            return Task.FromResult<IReadOnlyList<ServicioDeBooking>>([]);
        }

        var servicios = UmbracoProductCatalogSource.FichasDe(seccion, _variacion)
            .Select((ficha, orden) => Servicio(ficha, orden))
            .ToList();
        return Task.FromResult<IReadOnlyList<ServicioDeBooking>>(servicios);
    }

    private static ServicioDeBooking Servicio(IPublishedContent ficha, int orden)
    {
        var nombre = ficha.Value<string>("productName") is { Length: > 0 } n ? n.Trim() : ficha.Name ?? string.Empty;
        var imagenes = MediaPickerReader.ReadMediaUrls(ficha, "productImages");
        return new ServicioDeBooking(
            Id: ficha.Key.ToString(),
            Nombre: nombre,
            Categoria: ficha.Parent?.ContentType.Alias == CategoriaAlias ? ficha.Parent.Name : null,
            Detalle: ficha.Value<string>("productSubtitle"),
            Precio: PrecioAutorado.EsInequivoco(ficha.Value<string>("productPriceBase")?.Trim(), out var precio) && precio > 0m ? precio : null,
            Imagen: imagenes.Count > 0 ? imagenes[0] : null,
            Imagenes: imagenes,
            Descripcion: ficha.Value<string>("productDescriptionText") ?? string.Empty,
            Url: ficha.Url(),
            Orden: orden);
    }
}
