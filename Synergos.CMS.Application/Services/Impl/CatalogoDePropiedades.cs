using System.Globalization;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// Los inmuebles en las lecturas genéricas (D-VERT-3, tanda 1): <c>api/lecturas/propiedades/…</c> lista lo que lista
/// el buscador de la app, con el mismo descriptor, y la ficha es la del inmueble.
/// </summary>
/// <remarks>
/// <para><b>Sobre la fachada</b>, como Eventos: el buscador mezcla los inmuebles que publicó el agente.</para>
///
/// <para><b>Un canon no es un precio de venta.</b> La operación viaja como la escribe el catálogo (<c>arriendo</c>/
/// <c>venta</c>; la API de la app la traduce a <c>rent</c>/<c>sale</c> al salir, en <c>RealtyController</c>), y un arriendo
/// lleva además <c>periodo: mes</c>, para que la tarjeta no pinte el canon como si fuera el precio del inmueble. Se aceptan
/// las dos grafías, como en <c>FuentesDeCatalogo</c>. El contacto del agente no viaja.</para>
/// </remarks>
public static class CatalogoDePropiedades
{
    /// <summary>La clave de Propiedades en <c>api/lecturas/{vertical}</c>.</summary>
    public const string Vertical = "propiedades";

    private static readonly HashSet<string> Arriendos = new(StringComparer.OrdinalIgnoreCase) { "rent", "arriendo" };

    /// <summary>Los inmuebles del buscador como lectura genérica.</summary>
    public static ILecturaDelCatalogo Lectura(IPropertyCatalogProvider inmuebles, CatalogSettings ajustes, IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(inmuebles);
        ArgumentNullException.ThrowIfNull(ajustes);
        return new LecturaDelCatalogo<PropertyListing>(
            Vertical,
            new FuenteDeLaFachada<PropertyListing>(async ct =>
                (await inmuebles.SearchAsync(new PropertyQuery(), ct).ConfigureAwait(false)).Listings),
            new InMemoryCatalogIndex<PropertyListing>(StubPropertyCatalogProvider.Descriptor, ajustes),
            Proyeccion(precios),
            ajustes.MaxTake,
            async (id, ct) => await inmuebles.GetListingAsync(id, ct).ConfigureAwait(false) is { } inmueble
                ? new FichaDelCatalogo(
                    Elemento(inmueble.Summary, precios),
                    inmueble.Description ?? string.Empty,
                    inmueble.Gallery is { Count: > 0 } galeria ? galeria : Imagenes(inmueble.Summary),
                    [],
                    [])
                : null);
    }

    /// <summary>Un inmueble en la forma neutra: la operación, el tipo, el lugar, las medidas y el precio o canon.</summary>
    internal static ProyeccionDelCatalogo<PropertyListing> Proyeccion(IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(precios);
        return new ProyeccionDelCatalogo<PropertyListing>(
            Id: l => l.Id,
            Elemento: l => Elemento(l, precios),
            Ficha: l => new FichaDelCatalogo(Elemento(l, precios), string.Empty, Imagenes(l), [], []));
    }

    private static ElementoDelCatalogo Elemento(PropertyListing l, IPriceFormatter precios)
    {
        var atributos = new Dictionary<string, string>(StringComparer.Ordinal);
        Poner(atributos, "operacion", l.Operation);
        Poner(atributos, "tipo", l.Type);
        Poner(atributos, "ciudad", l.City);
        Poner(atributos, "barrio", l.Neighborhood);
        if (l.Operation is { } operacion && Arriendos.Contains(operacion.Trim()))
        {
            atributos["periodo"] = "mes";
        }
        Contar(atributos, "habitaciones", l.Beds);
        Contar(atributos, "banos", l.Baths);
        Contar(atributos, "areaM2", l.AreaM2);
        Contar(atributos, "estrato", l.Stratum);
        Contar(atributos, "parqueaderos", l.Parking);

        return new ElementoDelCatalogo(
            Id: l.Id,
            Titulo: l.Title,
            Imagen: string.IsNullOrWhiteSpace(l.ImageUrl) ? null : l.ImageUrl,
            Precio: l.Price > 0 ? new Precio(l.Price, l.Currency, precios.Format(l.Price, l.Currency)) : null,
            PrecioAntes: null,
            Calificacion: null,
            Disponibles: null,
            Atributos: atributos);
    }

    private static IReadOnlyList<string> Imagenes(PropertyListing l)
        => string.IsNullOrWhiteSpace(l.ImageUrl) ? [] : [l.ImageUrl];

    private static void Poner(Dictionary<string, string> atributos, string clave, string? valor)
    {
        if (!string.IsNullOrWhiteSpace(valor))
        {
            atributos[clave] = valor.Trim();
        }
    }

    private static void Contar(Dictionary<string, string> atributos, string clave, int valor)
    {
        if (valor > 0)
        {
            atributos[clave] = valor.ToString(CultureInfo.InvariantCulture);
        }
    }
}
