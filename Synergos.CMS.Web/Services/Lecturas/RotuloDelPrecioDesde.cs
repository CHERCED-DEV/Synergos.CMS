using System.Globalization;
using Synergos.CMS.Application.Services.Impl;
using Umbraco.Cms.Core.Dictionary;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// El rótulo del «desde» de una estadía (006, vuelta 4, D-006-P4): lo elige la lectura de Viajes con su clave de
/// diccionario, y el listado lo pinta tal cual, sin saber de noches.
/// </summary>
/// <remarks>
/// <b>En la cultura del sitio de la petición</b> (vuelta 5, D-006-P5, lo menor 2): la API de las lecturas no es una página,
/// así que su hilo corre en la cultura del servidor y el rótulo salía en inglés («From $ 198.000 per night») mientras el
/// HTML decía «Desde … por noche». Se lee con la cultura que da <see cref="SitioDeLaPeticion"/> (la de su dominio o la por
/// defecto), la misma en la página y en la API; y sin cambiar la del hilo, que es la que formatea números.
/// </remarks>
public static class RotuloDelPrecioDesde
{
    /// <summary>La clave del diccionario: «Desde {0} por noche», con <c>{0}</c> el precio como se lee.</summary>
    public const string Clave = "Stay.PriceFrom";

    /// <summary>
    /// <paramref name="plantilla"/> con <paramref name="texto"/> puesto. Una plantilla vacía, la clave misma, una sin
    /// <c>{0}</c> o una mal formada caen a <see cref="CatalogoDeEstadias.RotuloPorDefecto"/>: un rótulo roto no tumba la
    /// página ni esconde el precio.
    /// </summary>
    public static string Rotulo(string? plantilla, string texto)
        => ConPlantilla(plantilla, Clave, texto) ?? CatalogoDeEstadias.RotuloDe(texto);

    /// <summary>
    /// El rótulo con la plantilla del diccionario en la cultura del sitio de la petición: el que usan las lecturas de
    /// estadías y de habitaciones, en la página y en la API.
    /// </summary>
    /// <param name="culturaDelSitio">La cultura del sitio de la petición (<see cref="SitioResuelto.Cultura"/>).</param>
    public static Func<string, string> DelSitio(ICultureDictionaryFactory? diccionarios, Func<string?> culturaDelSitio)
    {
        ArgumentNullException.ThrowIfNull(culturaDelSitio);
        return texto => Rotulo(Plantilla(diccionarios, culturaDelSitio(), Clave), texto);
    }

    /// <summary>La cultura con nombre <paramref name="delSitio"/>; sin ella, o con una que no existe, la del hilo.</summary>
    public static CultureInfo Cultura(string? delSitio)
    {
        if (!string.IsNullOrWhiteSpace(delSitio))
        {
            try
            {
                return CultureInfo.GetCultureInfo(delSitio);
            }
            catch (CultureNotFoundException)
            {
            }
        }

        return CultureInfo.CurrentUICulture;
    }

    /// <summary>La plantilla de <paramref name="clave"/> en el diccionario, en la cultura <paramref name="cultura"/>.</summary>
    internal static string? Plantilla(ICultureDictionaryFactory? diccionarios, string? cultura, string clave)
        => diccionarios?.CreateDictionary(Cultura(cultura))[clave];

    /// <summary>
    /// <paramref name="plantilla"/> con <paramref name="valor"/> en su <c>{0}</c>, o null si la plantilla no sirve: vacía, la
    /// clave misma (el diccionario sin la entrada), sin <c>{0}</c> o mal formada.
    /// </summary>
    internal static string? ConPlantilla(string? plantilla, string clave, object valor)
    {
        if (string.IsNullOrWhiteSpace(plantilla)
            || string.Equals(plantilla, clave, StringComparison.Ordinal)
            || !plantilla.Contains("{0}", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return string.Format(CultureInfo.CurrentCulture, plantilla, valor);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>
/// Los textos de una habitación que salen del diccionario (006, vuelta 5, D-006-P5): «Hasta {0} huéspedes», en la tarjeta
/// de la lectura <c>habitaciones</c> y en la página de la habitación, con la misma regla del rótulo del «desde».
/// </summary>
public static class TextosDeLaHabitacion
{
    /// <summary>La clave del diccionario: «Hasta {0} huéspedes», con <c>{0}</c> cuántos caben.</summary>
    public const string ClaveCapacidad = "Stay.Room.MaxGuests";

    /// <summary>
    /// <paramref name="plantilla"/> con <paramref name="huespedes"/> puesto; una plantilla que no sirve cae a
    /// <see cref="CatalogoDeHabitaciones.CapacidadPorDefecto"/>.
    /// </summary>
    public static string Capacidad(string? plantilla, int huespedes)
        => RotuloDelPrecioDesde.ConPlantilla(plantilla, ClaveCapacidad, huespedes) ?? CatalogoDeHabitaciones.CapacidadDe(huespedes);

    /// <summary>«Hasta N huéspedes» con la plantilla del diccionario en la cultura del sitio de la petición.</summary>
    public static Func<int, string> DelSitio(ICultureDictionaryFactory? diccionarios, Func<string?> culturaDelSitio)
    {
        ArgumentNullException.ThrowIfNull(culturaDelSitio);
        return huespedes => Capacidad(RotuloDelPrecioDesde.Plantilla(diccionarios, culturaDelSitio(), ClaveCapacidad), huespedes);
    }
}
