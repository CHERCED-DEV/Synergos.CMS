using System.Globalization;
using Synergos.CMS.Application.Services.Impl;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// El rótulo del «desde» de una estadía (006, vuelta 4, D-006-P4): lo elige la lectura de Viajes con su clave de
/// diccionario, y el listado lo pinta tal cual, sin saber de noches.
/// </summary>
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
    {
        if (!string.IsNullOrWhiteSpace(plantilla)
            && !string.Equals(plantilla, Clave, StringComparison.Ordinal)
            && plantilla.Contains("{0}", StringComparison.Ordinal))
        {
            try
            {
                return string.Format(CultureInfo.CurrentCulture, plantilla, texto);
            }
            catch (FormatException)
            {
            }
        }

        return CatalogoDeEstadias.RotuloDe(texto);
    }
}
