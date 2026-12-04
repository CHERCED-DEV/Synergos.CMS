namespace Synergos.CMS.Application.Configuration;

/// <summary>
/// «Mi reserva» de la directa (006-viajes-hoteles, D-006-H2): sección <c>Synergos:Viajes:Reserva</c>, ANIDADA bajo la
/// del vertical como <c>Synergos:Eventos:Ticket</c> (#154), y POCO propio: el cliente de <c>Synergos:Viajes</c> no tiene
/// por qué cargar la llave con que se firman los enlaces.
/// </summary>
public sealed class ReservaSettings
{
    /// <summary>La sección de configuración.</summary>
    public const string Seccion = "Synergos:Viajes:Reserva";

    /// <summary>El marcador de la ruta que se llena con la llave de la reserva.</summary>
    public const string Marcador = "{llave}";

    /// <summary>
    /// El secreto con que se firma la llave del enlace de «Mi reserva». <b>Vacío NO es «no firmar»</b>: el host genera
    /// una llave la primera vez y la guarda cifrada (DataProtection), como la del QR de las entradas. Poblarlo es lo que
    /// deja rotarla y compartirla entre instancias. Sin default literal: un secreto del repo es un secreto conocido.
    /// </summary>
    public string? SigningSecret { get; init; }

    /// <summary>
    /// La página que abre la reserva desde el correo, con UN parámetro cuyo valor es <see cref="Marcador"/>
    /// (<c>/hoteles/mi-reserva/?reserva={llave}</c>): el mismo trato que la ruta del aviso de la puerta (G-15).
    /// </summary>
    public string Ruta { get; init; } = "/hoteles/mi-reserva/?reserva={llave}";

    /// <summary>
    /// Qué le falta a <paramref name="ruta"/> para ser la de «Mi reserva», o <c>null</c> si vale: del sitio (<c>/…</c>,
    /// nunca de otro origen) y con UN solo parámetro con marcador en la consulta, y ese marcador es <see cref="Marcador"/>.
    /// </summary>
    public static string? ProblemaDeLaRuta(string? ruta)
    {
        if (string.IsNullOrWhiteSpace(ruta) || ruta[0] != '/' || ruta.StartsWith("//", StringComparison.Ordinal))
        {
            return $"{Seccion}:Ruta «{ruta}» tiene que ser una ruta del sitio (/…).";
        }

        var consulta = ruta.IndexOf('?', StringComparison.Ordinal) is var i and >= 0 ? ruta[(i + 1)..] : string.Empty;
        var conMarcador = consulta.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(par => par.Split('=', 2))
            .Where(par => par.Length == 2 && par[1].StartsWith('{') && par[1].EndsWith('}'))
            .ToList();
        if (conMarcador.Count != 1 || conMarcador[0][1] != Marcador)
        {
            return $"{Seccion}:Ruta «{ruta}» tiene que llevar UN parámetro con {Marcador} en la consulta (?reserva={Marcador}).";
        }
        return null;
    }

    /// <summary>El parámetro de la consulta que lleva la llave (<c>reserva</c>): el que lee la página de destino.</summary>
    public static string ParametroDe(string ruta)
    {
        var consulta = ruta[(ruta.IndexOf('?', StringComparison.Ordinal) + 1)..];
        return consulta.Split('&').Select(par => par.Split('=', 2)).First(par => par.Length == 2 && par[1] == Marcador)[0];
    }

    /// <summary>La ruta con la llave puesta, escapada para ir en la consulta.</summary>
    public string EnlaceCon(string llave) => Ruta.Replace(Marcador, Uri.EscapeDataString(llave), StringComparison.Ordinal);

    /// <summary>
    /// La llave en <paramref name="pagina"/>, una página que declara el contenido (D-006-H3), con el MISMO parámetro de
    /// <see cref="Ruta"/>: es el que lee el asistente de la página. <c>null</c> si no es una ruta del sitio (<c>/…</c>).
    /// </summary>
    public string? EnlaceEn(string? pagina, string llave)
    {
        if (string.IsNullOrWhiteSpace(pagina) || pagina[0] != '/' || pagina.StartsWith("//", StringComparison.Ordinal)
            || pagina.Contains('\\', StringComparison.Ordinal) || pagina.Contains('#', StringComparison.Ordinal))
        {
            return null;
        }
        var separador = pagina.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return $"{pagina}{separador}{ParametroDe(Ruta)}={Uri.EscapeDataString(llave)}";
    }
}
