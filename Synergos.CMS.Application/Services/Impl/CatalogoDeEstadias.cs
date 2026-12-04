using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// Los alojamientos de Viajes en las lecturas genéricas (D-VERT-3, tanda 1): <c>api/lecturas/viajes/…</c> lista las
/// estadías del catálogo, las mismas que la app muestra cuando una oferta de la búsqueda cae en ellas.
/// </summary>
/// <remarks>
/// <para><b>El precio es el «desde» del motor, no uno escrito aquí</b> (006, vuelta 4, D-006-P4). Lo que cuesta una
/// estadía depende de las fechas y lo dice el motor que cobra; un precio escrito en el contenido sería uno que nadie
/// ofrece. Con <see cref="PrecioDesdeDeLasEstadias"/>, cada estadía lleva lo más barato que el motor cotiza en la noche de
/// referencia; sin él, o sin «desde», va sin precio. Lo que se lista sigue siendo el ALOJAMIENTO, no la oferta: la
/// búsqueda da una fila por habitación y tarifa.</para>
///
/// <para>La calificación viaja sólo si sale de opiniones.</para>
/// </remarks>
public static class CatalogoDeEstadias
{
    /// <summary>La clave de las estadías de Viajes en <c>api/lecturas/{vertical}</c>.</summary>
    public const string Vertical = "viajes";

    /// <summary>El campo de la faceta de destino (el de <c>?filtro.ciudad=</c>).</summary>
    public const string CampoCiudad = "ciudad";

    /// <summary>El rótulo del «desde» si el diccionario no dice otro: <c>{0}</c> es el precio como se lee.</summary>
    public const string RotuloPorDefecto = "Desde {0} por noche";

    private static readonly System.Text.CompositeFormat PlantillaPorDefecto = System.Text.CompositeFormat.Parse(RotuloPorDefecto);

    /// <summary><see cref="RotuloPorDefecto"/> con <paramref name="texto"/> puesto («Desde $ 198.000 por noche»).</summary>
    public static string RotuloDe(string texto)
        => string.Format(System.Globalization.CultureInfo.InvariantCulture, PlantillaPorDefecto, texto);

    /// <summary>
    /// Las estadías como lectura genérica, sobre la fuente que lee la app. Con <paramref name="desde"/>, cada estadía lleva
    /// su «desde» con el rótulo de <paramref name="rotulo"/> (o <see cref="RotuloPorDefecto"/>).
    /// </summary>
    public static ILecturaDelCatalogo Lectura(
        ICatalogSource<StayDetail> fuente,
        CatalogSettings ajustes,
        PrecioDesdeDeLasEstadias? desde = null,
        Func<string, string>? rotulo = null)
    {
        ArgumentNullException.ThrowIfNull(ajustes);
        var lectura = new LecturaDelCatalogo<StayDetail>(
            Vertical,
            fuente,
            new InMemoryCatalogIndex<StayDetail>(Descriptor, ajustes),
            Proyeccion,
            ajustes.MaxTake);
        return desde is null
            ? lectura
            : new LecturaDeEstadiasConPrecio(
                lectura,
                fuente,
                desde,
                rotulo ?? RotuloDe);
    }

    /// <summary>
    /// Se busca por nombre, ciudad y región y se refina por destino. Se ordena como el editor ordena el árbol del CMS
    /// (D-006-P4b), con el nombre de desempate: así el orden lo decide quien compone, no la pieza. Lo que no tiene lugar en
    /// el árbol (la muestra sembrada) va después, por nombre.
    /// </summary>
    internal static CatalogDescriptor<StayDetail> Descriptor { get; } = new(
        idOf: s => s.StayId,
        searchFields: new[]
        {
            new CatalogSearchField<StayDetail>(5, s => s.Name),
            new CatalogSearchField<StayDetail>(3, s => s.City),
            new CatalogSearchField<StayDetail>(2, s => s.Region),
        },
        defaultOrder: estadias => estadias
            .OrderBy(s => s.TreeOrder ?? int.MaxValue)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
        filters: new CatalogFilter<StayDetail>[]
        {
            new CatalogTermFilter<StayDetail>(CampoCiudad, "Destino", s => new[] { s.City }),
        });

    /// <summary>Un alojamiento en la forma neutra: su nombre, su lugar, su foto y sus opiniones.</summary>
    internal static ProyeccionDelCatalogo<StayDetail> Proyeccion { get; } = new(
        Id: s => s.StayId,
        Elemento: Elemento,
        Ficha: s => new FichaDelCatalogo(
            Elemento: Elemento(s),
            Descripcion: s.Description ?? string.Empty,
            Imagenes: s.Gallery ?? [],
            Opciones: [],
            Preguntas: []));

    private static ElementoDelCatalogo Elemento(StayDetail s)
    {
        var atributos = new Dictionary<string, string>(StringComparer.Ordinal);
        Poner(atributos, CampoCiudad, s.City);
        Poner(atributos, "region", s.Region);

        return new ElementoDelCatalogo(
            Id: s.StayId,
            Titulo: s.Name,
            Imagen: s.Gallery?.FirstOrDefault(g => !string.IsNullOrWhiteSpace(g)),
            Precio: null,
            PrecioAntes: null,
            Calificacion: s.Reviews is { Count: > 0 } opiniones ? new Calificacion(opiniones.Average, opiniones.Count) : null,
            Disponibles: null,
            Atributos: atributos,
            Url: string.IsNullOrWhiteSpace(s.Url) ? null : s.Url);
    }

    private static void Poner(Dictionary<string, string> atributos, string clave, string? valor)
    {
        if (!string.IsNullOrWhiteSpace(valor))
        {
            atributos[clave] = valor.Trim();
        }
    }
}
