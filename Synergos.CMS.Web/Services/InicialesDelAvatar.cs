namespace Synergos.CMS.Web.Services;

/// <summary>
/// Las iniciales de quien firma cuando no tiene foto, con la MISMA regla que <c>syn-avatar</c> (libs/shared): la
/// primera letra de la primera palabra y la de la última, en mayúsculas; «?» si no hay nombre. Así la ficha del
/// artículo (<c>PostPage</c>) y la tarjeta del feed dicen lo mismo del mismo autor: «Fogón de Casa» es FC en las dos
/// (D-016-C2).
/// </summary>
/// <remarks>
/// No es <c>ListadoDelCatalogoEnLaPagina.Iniciales</c>: ésa toma las dos PRIMERAS palabras y salta los títulos
/// («Dr.»), y «Fogón de Casa» saldría FD en la ficha y FC en el feed.
/// </remarks>
public static class InicialesDelAvatar
{
    public static string De(string? nombre)
    {
        var partes = (nombre ?? string.Empty).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (partes.Length == 0)
        {
            return "?";
        }

        var primera = partes[0][0].ToString();
        var ultima = partes.Length > 1 ? partes[^1][0].ToString() : string.Empty;
        return (primera + ultima).ToUpperInvariant();
    }
}
