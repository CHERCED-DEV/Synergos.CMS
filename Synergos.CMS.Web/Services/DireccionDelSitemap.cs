namespace Synergos.CMS.Web.Services;

/// <summary>
/// La dirección de una página en un sitemap, codificada (D-011-R1). Umbraco da la ruta con sus tildes
/// (<c>/booking/consultoria/asesoría-express-30-min/</c>) y el sitemap la escribía así: el protocolo pide una URL
/// codificada, y quien la seguía tal cual recibía un 404. Codificada da 200.
/// </summary>
/// <remarks>
/// Se codifica cada segmento de la ruta, y lo que ya venía codificado no se vuelve a codificar (<c>%C3%AD</c> sigue igual,
/// no pasa a <c>%25C3%25AD</c>). La consulta, si la hay, se deja como está.
/// </remarks>
public static class DireccionDelSitemap
{
    public static string Loc(string hostBase, string rutaRelativa)
    {
        ArgumentNullException.ThrowIfNull(hostBase);
        ArgumentNullException.ThrowIfNull(rutaRelativa);

        var corte = rutaRelativa.IndexOfAny(['?', '#']);
        var ruta = corte < 0 ? rutaRelativa : rutaRelativa[..corte];
        var resto = corte < 0 ? string.Empty : rutaRelativa[corte..];

        var codificada = string.Join('/', ruta.Split('/').Select(segmento => Uri.EscapeDataString(Uri.UnescapeDataString(segmento))));
        return hostBase + codificada + resto;
    }
}
