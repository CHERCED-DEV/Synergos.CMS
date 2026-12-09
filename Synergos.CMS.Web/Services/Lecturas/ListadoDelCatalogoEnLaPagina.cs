using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Una tarjeta del listado: el nombre, el dato que va debajo, la imagen si la hay y las iniciales si no, y la página del
/// elemento si la tiene (006, vuelta 3: una estadía).
/// </summary>
/// <param name="Precio">
/// El precio como lo trae la lectura (006, vuelta 4): su rótulo si lo dice («Desde $ 198.000 por noche»), y si no, el
/// precio como se lee. Sin precio en la lectura, nada: la tarjeta sale como antes.
/// </param>
public sealed record TarjetaDelListado(
    string Id,
    string Titulo,
    string? Subtitulo,
    string? Imagen,
    string Iniciales,
    string? Url = null,
    string? Precio = null);

/// <summary>Lo que pinta el parcial del listado: las tarjetas y lo que pone quien lo coloca (006, vuelta 3).</summary>
/// <param name="FormaDeImagen">
/// La «Forma de la imagen» del bloque (D-006-P5): <see cref="ListadoDelCatalogoEnLaPagina.FormaPortada"/>,
/// <see cref="ListadoDelCatalogoEnLaPagina.FormaAvatar"/> o, sin valor, la automática.
/// </param>
public sealed record ListadoEnLaPagina(
    IReadOnlyList<TarjetaDelListado> Tarjetas,
    string? Titulo,
    string? Subtitulo,
    string? CtaLabel,
    string? CtaUrl,
    string? ItemParam,
    string Clases,
    string? FormaDeImagen = null);

/// <summary>
/// Lo que pinta el bloque «Listado del catálogo» (<c>elementCompCatalogList</c>, 003-salud-cita D-003-V2): la lectura
/// genérica de un vertical (la misma de <c>api/lecturas/{vertical}/catalogo</c>) en tarjetas. «Equipo» de Salud compone
/// así el directorio de <c>professionalPage</c>, en vez de tres médicos escritos a mano.
/// </summary>
/// <remarks>
/// Sin nada que listar el bloque no pinta nada, y su sección tampoco (se degrada por AUSENCIA). Una lectura que falla
/// tampoco pinta nada: no se dice «no hay profesionales» de lo que no se pudo leer.
/// </remarks>
public static class ListadoDelCatalogoEnLaPagina
{
    /// <summary>Cuántos se muestran si el editor no dice cuántos.</summary>
    public const int MaximoPorDefecto = 12;

    /// <summary>El tope: una página del listado de la lectura genérica.</summary>
    public const int MaximoPermitido = 48;

    /// <summary>«Forma de la imagen»: la regla de siempre, portada si la tarjeta tiene página y avatar si no.</summary>
    public const string FormaAutomatica = "Automática";

    /// <summary>«Forma de la imagen»: la foto de ancho entero, tenga o no página la tarjeta.</summary>
    public const string FormaPortada = "Portada";

    /// <summary>«Forma de la imagen»: la foto en el círculo pequeño, tenga o no página la tarjeta.</summary>
    public const string FormaAvatar = "Avatar";

    /// <summary>
    /// La clase de la foto de una tarjeta (D-006-P5). La forma ya no sale sólo de si la tarjeta tiene página: el editor
    /// puede pedir portada o avatar. Sin forma, o con una que no conoce, es la regla de antes: portada con página, avatar
    /// sin ella. Hoteles la usa para las habitaciones, que van sin página y con la foto como portada.
    /// </summary>
    public static string ClaseDeLaImagen(string? forma, string? url) => forma?.Trim() switch
    {
        FormaPortada => "syn-catalog-list__cover",
        FormaAvatar => "syn-catalog-list__image",
        _ => string.IsNullOrWhiteSpace(url) ? "syn-catalog-list__image" : "syn-catalog-list__cover",
    };

    /// <summary>El máximo que escribió el editor (texto con dígitos), dentro de 1…<see cref="MaximoPermitido"/>.</summary>
    public static int Maximo(string? escrito)
        => int.TryParse(escrito, out var maximo) && maximo > 0 ? Math.Min(maximo, MaximoPermitido) : MaximoPorDefecto;

    /// <summary>Las tarjetas de una página del listado, con <paramref name="atributo"/> como dato bajo el nombre.</summary>
    public static IReadOnlyList<TarjetaDelListado> Tarjetas(ListadoDelCatalogo listado, string? atributo)
    {
        ArgumentNullException.ThrowIfNull(listado);
        var clave = atributo?.Trim();
        return listado.Elementos
            .Where(e => !string.IsNullOrWhiteSpace(e.Titulo))
            .Select(e => new TarjetaDelListado(
                e.Id,
                e.Titulo.Trim(),
                !string.IsNullOrEmpty(clave) && e.Atributos.TryGetValue(clave, out var valor) && !string.IsNullOrWhiteSpace(valor)
                    ? valor.Trim()
                    : null,
                string.IsNullOrWhiteSpace(e.Imagen) ? null : e.Imagen,
                Iniciales(e.Titulo),
                string.IsNullOrWhiteSpace(e.Url) ? null : e.Url,
                PrecioDe(e.Precio)))
            .ToList();
    }

    /// <summary>Lo que dice la tarjeta del precio: el rótulo de la lectura si lo trae, y si no, el precio como se lee.</summary>
    public static string? PrecioDe(Precio? precio)
    {
        var texto = string.IsNullOrWhiteSpace(precio?.Rotulo) ? precio?.Texto : precio.Rotulo;
        return string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();
    }

    /// <summary>
    /// El filtro que escribió el editor (006, vuelta 3): <c>campo=valor</c> o <c>campo=valor1,valor2</c>, con el campo de una
    /// faceta de la lectura (<c>ciudad=Salento,Filandia</c>). Vacío, o sin la forma, no filtra: el listado sale entero.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Filtros(string? escrito)
    {
        var texto = escrito?.Trim();
        var igual = texto?.IndexOf('=', StringComparison.Ordinal) ?? -1;
        if (string.IsNullOrEmpty(texto) || igual <= 0)
        {
            return new Dictionary<string, IReadOnlyList<string>>();
        }
        var campo = texto[..igual].Trim();
        var valores = texto[(igual + 1)..]
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        return campo.Length == 0 || valores.Count == 0
            ? new Dictionary<string, IReadOnlyList<string>>()
            : new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [campo] = valores };
    }

    /// <summary>
    /// Las iniciales del nombre, sin el título que lo antecede («Dra. Laura Méndez» → «LM»): las tarjetas de personas
    /// van sin foto (D-016-C18).
    /// </summary>
    public static string Iniciales(string? nombre)
    {
        var palabras = (nombre ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => !p.EndsWith('.') && char.IsLetter(p[0]))
            .ToList();
        return palabras.Count switch
        {
            0 => string.Empty,
            1 => char.ToUpperInvariant(palabras[0][0]).ToString(),
            _ => string.Concat(char.ToUpperInvariant(palabras[0][0]), char.ToUpperInvariant(palabras[1][0])),
        };
    }

    /// <summary>
    /// El enlace del botón de una tarjeta con su id en <paramref name="parametro"/>, antes del <c>#</c>
    /// («/healthcare/#/ehr/agendar» → «/healthcare/?profesional=laura-mendez#/ehr/agendar»). Es opcional por instancia
    /// (D-016-C24): sin parámetro, o con uno que no sea sólo letras minúsculas, el enlace queda como lo escribió el editor.
    /// Quien lo recibe decide si casa con algo que existe.
    /// </summary>
    public static string? EnlaceConElId(string? enlace, string? parametro, string id)
    {
        var nombre = parametro?.Trim();
        if (string.IsNullOrEmpty(enlace) || string.IsNullOrEmpty(nombre) || !nombre.All(char.IsAsciiLetterLower)
            || string.IsNullOrWhiteSpace(id))
        {
            return enlace;
        }

        var almohadilla = enlace.IndexOf('#', StringComparison.Ordinal);
        var antes = almohadilla < 0 ? enlace : enlace[..almohadilla];
        var despues = almohadilla < 0 ? string.Empty : enlace[almohadilla..];
        var separador = antes.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return $"{antes}{separador}{nombre}={Uri.EscapeDataString(id.Trim())}{despues}";
    }

    /// <summary>
    /// Lee el listado de <paramref name="vertical"/> y lo vuelve tarjetas. Un vertical que no existe, uno sin nada
    /// publicado o una lectura caída dan la lista vacía, y el bloque no pinta nada.
    /// </summary>
    public static async Task<IReadOnlyList<TarjetaDelListado>> LeerAsync(
        IEnumerable<ILecturaDelCatalogo> lecturas,
        string? vertical,
        string? atributo,
        int maximo,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? filtros = null,
        ILogger? log = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lecturas);
        if (lecturas.DelVertical(vertical) is not { } lectura)
        {
            return [];
        }

        try
        {
            var consulta = new ConsultaDelCatalogo(
                Texto: null,
                Filtros: filtros ?? new Dictionary<string, IReadOnlyList<string>>(),
                Orden: null,
                Pagina: 1,
                PorPagina: Math.Clamp(maximo, 1, MaximoPermitido));
            return Tarjetas(await lectura.ListarAsync(consulta, cancellationToken), atributo);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "El listado del catálogo de {Vertical} no se pudo leer; el bloque no se pinta.", vertical);
            return [];
        }
    }
}
