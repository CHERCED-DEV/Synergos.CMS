using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// Las habitaciones de las estadías en las lecturas genéricas (006, vuelta 5, D-006-P5): <c>api/lecturas/habitaciones/…</c>
/// lista las que el editor escribió como <c>stayRoom</c> y su estadía vende, con su foto, «Hasta N huéspedes» y su «desde».
/// El id de cada una es su código del motor, el mismo que lleva «Reservar esta habitación» (<c>?habitacion=STE</c>).
/// </summary>
/// <remarks>
/// <para><b>Sin la URL de su página</b> (D4). La página de la habitación vive en Viajes; el sitio de Hoteles la lista con su
/// tema, y un enlace a Viajes lo haría saltar de tema. Su página la enlaza la de su estadía, que sí la conoce.</para>
///
/// <para><b>El precio es el «desde» del motor</b>, el mismo de <see cref="PrecioDesdeDeLasEstadias"/> por habitación: la
/// misma noche, la misma ocupación y la misma consulta. Sin él, la habitación va sin precio.</para>
/// </remarks>
public static class CatalogoDeHabitaciones
{
    /// <summary>La clave de las habitaciones en <c>api/lecturas/{vertical}</c>.</summary>
    public const string Vertical = "habitaciones";

    /// <summary>El campo de la estadía (<c>?filtro.estadia=ctg-bocagrande</c>).</summary>
    public const string CampoEstadia = "estadia";

    /// <summary>El campo de la ciudad de su estadía.</summary>
    public const string CampoCiudad = "ciudad";

    /// <summary>El dato que va bajo el nombre en la tarjeta: «Hasta 4 huéspedes».</summary>
    public const string CampoCapacidad = "capacidad";

    /// <summary>La capacidad si el diccionario no dice otra: <c>{0}</c> es el número de huéspedes.</summary>
    public const string CapacidadPorDefecto = "Hasta {0} huéspedes";

    private static readonly System.Text.CompositeFormat PlantillaDeCapacidad = System.Text.CompositeFormat.Parse(CapacidadPorDefecto);

    /// <summary><see cref="CapacidadPorDefecto"/> con <paramref name="huespedes"/> puesto («Hasta 4 huéspedes»).</summary>
    public static string CapacidadDe(int huespedes)
        => string.Format(System.Globalization.CultureInfo.InvariantCulture, PlantillaDeCapacidad, huespedes);

    /// <summary>
    /// Las habitaciones como lectura genérica. Con <paramref name="desde"/>, cada una lleva su «desde» con el rótulo de
    /// <paramref name="rotulo"/> (o <see cref="CatalogoDeEstadias.RotuloPorDefecto"/>); <paramref name="capacidad"/>
    /// escribe «Hasta N huéspedes» (o <see cref="CapacidadPorDefecto"/>).
    /// </summary>
    public static ILecturaDelCatalogo Lectura(
        ICatalogSource<StayRoomDetail> fuente,
        CatalogSettings ajustes,
        PrecioDesdeDeLasEstadias? desde = null,
        Func<string, string>? rotulo = null,
        Func<int, string>? capacidad = null)
    {
        ArgumentNullException.ThrowIfNull(ajustes);
        var lectura = new LecturaDelCatalogo<StayRoomDetail>(
            Vertical,
            fuente,
            new InMemoryCatalogIndex<StayRoomDetail>(Descriptor, ajustes),
            Proyeccion(capacidad ?? CapacidadDe),
            ajustes.MaxTake);
        return desde is null
            ? lectura
            : new LecturaDeHabitacionesConPrecio(lectura, desde, rotulo ?? CatalogoDeEstadias.RotuloDe);
    }

    /// <summary>
    /// Se busca por nombre, estadía y ciudad y se refina por estadía y ciudad. Se ordena como el editor ordena el árbol: su
    /// estadía primero y, dentro de ella, el orden de sus habitaciones.
    /// </summary>
    internal static CatalogDescriptor<StayRoomDetail> Descriptor { get; } = new(
        idOf: h => h.Code,
        searchFields: new[]
        {
            new CatalogSearchField<StayRoomDetail>(5, h => h.Name),
            new CatalogSearchField<StayRoomDetail>(3, h => h.StayName),
            new CatalogSearchField<StayRoomDetail>(2, h => h.City),
        },
        defaultOrder: habitaciones => habitaciones
            .OrderBy(h => h.TreeOrder ?? int.MaxValue)
            .ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase),
        filters: new CatalogFilter<StayRoomDetail>[]
        {
            new CatalogTermFilter<StayRoomDetail>(CampoEstadia, "Estadía", h => new[] { h.StayId }),
            new CatalogTermFilter<StayRoomDetail>(CampoCiudad, "Destino", h => string.IsNullOrWhiteSpace(h.City) ? [] : new[] { h.City }),
        });

    /// <summary>Una habitación en la forma neutra: su nombre, su foto, su capacidad y su estadía; sin URL (D4).</summary>
    internal static ProyeccionDelCatalogo<StayRoomDetail> Proyeccion(Func<int, string> capacidad) => new(
        Id: h => h.Code,
        Elemento: h => Elemento(h, capacidad),
        Ficha: h => new FichaDelCatalogo(
            Elemento: Elemento(h, capacidad),
            Descripcion: h.Description ?? string.Empty,
            Imagenes: h.Gallery ?? [],
            Opciones: [],
            Preguntas: []));

    private static ElementoDelCatalogo Elemento(StayRoomDetail h, Func<int, string> capacidad)
    {
        var atributos = new Dictionary<string, string>(StringComparer.Ordinal);
        Poner(atributos, CampoEstadia, h.StayId);
        Poner(atributos, CampoCiudad, h.City);
        if (h.MaxGuests is { } huespedes && huespedes > 0)
        {
            Poner(atributos, CampoCapacidad, capacidad(huespedes));
        }

        return new ElementoDelCatalogo(
            Id: h.Code,
            Titulo: h.Name,
            Imagen: h.Gallery?.FirstOrDefault(g => !string.IsNullOrWhiteSpace(g)),
            Precio: null,
            PrecioAntes: null,
            Calificacion: null,
            Disponibles: null,
            Atributos: atributos);
    }

    private static void Poner(Dictionary<string, string> atributos, string clave, string? valor)
    {
        if (!string.IsNullOrWhiteSpace(valor))
        {
            atributos[clave] = valor.Trim();
        }
    }
}
