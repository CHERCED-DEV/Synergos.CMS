using System.Globalization;

namespace Synergos.CMS.Web.Services;

/// <summary>
/// El <c>lang</c> de una página pública (D-016-Z7): la cultura del contenido con su región, <c>es-CO</c>, y no sólo el idioma.
/// El sitio escribe para Colombia («1.234,5», pesos), y lo que lee el <c>lang</c> para formatear (<c>Intl</c>) lo hace así.
/// </summary>
/// <remarks>
/// Sólo para los documentos que pinta Umbraco, donde la cultura es la del contenido. Las vistas de cuenta, administración y
/// correo corren con la del servidor, que puede ser otra región.
/// </remarks>
public static class IdiomaDelDocumento
{
    public static string De(CultureInfo cultura)
    {
        ArgumentNullException.ThrowIfNull(cultura);
        return string.IsNullOrEmpty(cultura.Name) ? cultura.TwoLetterISOLanguageName : cultura.Name;
    }
}
