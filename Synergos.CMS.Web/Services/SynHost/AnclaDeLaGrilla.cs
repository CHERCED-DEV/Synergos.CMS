using System.Text;

namespace Synergos.CMS.Web.Services.SynHost;

/// <summary>
/// El ancla de una grilla (<c>SynHost/DataGrid</c>, D-001-E1c): <c>listado-&lt;fuente&gt;</c>, como el <c>form-&lt;clave&gt;</c>
/// del formulario, para que un botón lleve a ella (<c>#listado-cursos</c>). La pone el código, nunca el editor:
/// <c>compDomAttributes</c> sigue sólo con <c>data-</c>.
/// </summary>
/// <remarks>
/// Ningún id se repite en una página: la primera grilla de una fuente se lo queda, y la segunda va sin id.
/// </remarks>
public static class AnclaDeLaGrilla
{
    /// <summary>El prefijo del id.</summary>
    public const string Prefijo = "listado-";

    private static readonly object LlaveDeLaPagina = new();

    /// <summary>
    /// El id de la grilla de <paramref name="fuente"/>: <see cref="Prefijo"/> más la fuente en minúsculas, con todo lo que
    /// no sea <c>[a-z0-9]</c> cambiado por <c>-</c>. Null si la fuente no deja nada.
    /// </summary>
    public static string? Id(string? fuente)
    {
        var texto = fuente?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(texto))
        {
            return null;
        }

        var limpio = new StringBuilder(texto.Length);
        foreach (var c in texto)
        {
            limpio.Append(c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '-');
        }

        var cuerpo = limpio.ToString().Trim('-');
        return cuerpo.Length == 0 ? null : Prefijo + cuerpo;
    }

    /// <summary>
    /// El id de la grilla de <paramref name="fuente"/> para ESTA página (<paramref name="pagina"/>, los
    /// <c>HttpContext.Items</c> de la petición): null si otra grilla ya se lo quedó.
    /// </summary>
    public static string? Reservar(string? fuente, IDictionary<object, object?>? pagina)
    {
        if (Id(fuente) is not { } id)
        {
            return null;
        }
        if (pagina is null)
        {
            return id;
        }

        if (!pagina.TryGetValue(LlaveDeLaPagina, out var valor) || valor is not HashSet<string> usados)
        {
            usados = new HashSet<string>(StringComparer.Ordinal);
            pagina[LlaveDeLaPagina] = usados;
        }

        return usados.Add(id) ? id : null;
    }

    /// <summary>
    /// La etiqueta del elemento (<c>&lt;synergos-…</c>) con el <paramref name="id"/>. Sin id, o si lo emitido no empieza por
    /// un elemento de Synergos (el comentario de un bundle que no resolvió), lo deja igual.
    /// </summary>
    public static string ConId(string html, string? id)
    {
        ArgumentNullException.ThrowIfNull(html);
        const string Apertura = "<synergos-";
        if (string.IsNullOrEmpty(id) || !html.StartsWith(Apertura, StringComparison.Ordinal))
        {
            return html;
        }

        var finDelNombre = Apertura.Length;
        while (finDelNombre < html.Length && (char.IsAsciiLetterOrDigit(html[finDelNombre]) || html[finDelNombre] == '-'))
        {
            finDelNombre++;
        }

        return string.Concat(html.AsSpan(0, finDelNombre), $" id=\"{id}\"", html.AsSpan(finDelNombre));
    }
}
