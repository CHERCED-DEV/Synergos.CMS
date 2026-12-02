using System.Globalization;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// Los equipos de Alquiler en las lecturas genéricas (D-VERT-3, tanda 2): <c>api/lecturas/alquiler/…</c> lista lo que
/// lista el catálogo de la app, en su orden, y la ficha es la del equipo con sus tramos de tarifa.
/// </summary>
/// <remarks>
/// <para><b>Un precio por día no es un precio.</b> La tarjeta lleva la tarifa diaria con <c>periodo: dia</c>, y la
/// ficha cada tramo («desde N días») con su precio por día. La garantía y los días mínimo y máximo viajan como datos.</para>
///
/// <para><b>Las unidades del inventario no son disponibilidad</b>: cuántos equipos quedan depende de las fechas y lo
/// dice la agenda, así que la tarjeta no lo afirma.</para>
/// </remarks>
public static class CatalogoDeAlquiler
{
    /// <summary>La clave de Alquiler en <c>api/lecturas/{vertical}</c>.</summary>
    public const string Vertical = "alquiler";

    /// <summary>El campo de la faceta de categoría (el de <c>?filtro.categoria=</c>).</summary>
    public const string CampoCategoria = "categoria";

    /// <summary>Los equipos del catálogo como lectura genérica.</summary>
    public static ILecturaDelCatalogo Lectura(IEquipmentCatalogProvider equipos, CatalogSettings ajustes, IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(equipos);
        ArgumentNullException.ThrowIfNull(ajustes);
        ArgumentNullException.ThrowIfNull(precios);
        return new LecturaDelCatalogo<RentalEquipment>(
            Vertical,
            new FuenteDeLaFachada<RentalEquipment>(ct => equipos.ListAsync(null, ct)),
            new InMemoryCatalogIndex<RentalEquipment>(Descriptor, ajustes),
            Proyeccion(precios),
            ajustes.MaxTake,
            async (id, ct) => await equipos.GetAsync(id, ct).ConfigureAwait(false) is { } equipo
                ? Ficha(equipo, precios)
                : null);
    }

    /// <summary>
    /// Se busca por nombre, categoría y resumen, se refina por categoría y se ordena por nombre, que es el orden del
    /// catálogo de la app (<see cref="CatalogEquipmentCatalogProvider"/>).
    /// </summary>
    internal static CatalogDescriptor<RentalEquipment> Descriptor { get; } = new(
        idOf: e => e.Id,
        searchFields: new[]
        {
            new CatalogSearchField<RentalEquipment>(5, e => e.Name),
            new CatalogSearchField<RentalEquipment>(3, e => e.Category),
            new CatalogSearchField<RentalEquipment>(1, e => e.Summary),
        },
        defaultOrder: equipos => equipos.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
        filters: new CatalogFilter<RentalEquipment>[]
        {
            new CatalogTermFilter<RentalEquipment>(CampoCategoria, "Categoría", e => new[] { e.Category }),
        });

    /// <summary>Un equipo en la forma neutra: su categoría y su tarifa por día.</summary>
    internal static ProyeccionDelCatalogo<RentalEquipment> Proyeccion(IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(precios);
        return new ProyeccionDelCatalogo<RentalEquipment>(
            Id: e => e.Id,
            Elemento: e => Elemento(e, precios),
            Ficha: e => Ficha(e, precios));
    }

    /// <summary>La ficha del equipo: su descripción, su galería y cada tramo de tarifa con su precio por día.</summary>
    internal static FichaDelCatalogo Ficha(RentalEquipment e, IPriceFormatter precios) => new(
        Elemento: Elemento(e, precios),
        Descripcion: string.IsNullOrWhiteSpace(e.Description) ? e.Summary : e.Description,
        Imagenes: e.GalleryUrls is { Count: > 0 } galeria ? galeria : Imagenes(e),
        Opciones: (e.Rates ?? [])
            .Select(t => new OpcionDelElemento(t.Code, t.Label, new Precio(t.PerDay, e.Currency, precios.Format(t.PerDay, e.Currency)), null))
            .ToList(),
        Preguntas: []);

    private static ElementoDelCatalogo Elemento(RentalEquipment e, IPriceFormatter precios)
    {
        var atributos = new Dictionary<string, string>(StringComparer.Ordinal);
        Poner(atributos, CampoCategoria, e.Category);
        Poner(atributos, "resumen", e.Summary);
        if (e.DailyRate > 0)
        {
            atributos["periodo"] = "dia";
        }
        if (e.Deposit > 0)
        {
            atributos["garantia"] = e.Deposit.ToString(CultureInfo.InvariantCulture);
        }
        Contar(atributos, "minDias", e.MinDays);
        Contar(atributos, "maxDias", e.MaxDays);

        return new ElementoDelCatalogo(
            Id: e.Id,
            Titulo: e.Name,
            Imagen: string.IsNullOrWhiteSpace(e.CoverUrl) ? null : e.CoverUrl,
            Precio: e.DailyRate > 0 ? new Precio(e.DailyRate, e.Currency, precios.Format(e.DailyRate, e.Currency)) : null,
            PrecioAntes: null,
            Calificacion: null,
            Disponibles: null,
            Atributos: atributos);
    }

    private static IReadOnlyList<string> Imagenes(RentalEquipment e)
        => string.IsNullOrWhiteSpace(e.CoverUrl) ? [] : [e.CoverUrl];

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
