using System.Globalization;
using System.Text;
using System.Text.Json;
using Synergos.CMS.Interfaces.SynHost;

namespace Synergos.CMS.Web.Services;

/// <summary>
/// Builds the light-DOM SSR fallback markup that the content-bearing
/// <c>Views/Partials/SynHost/*.cshtml</c> partials hand to
/// <c>SynHostEmitRequest.FallbackHtml</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> <c>DefaultSynHostEmitter</c> has honoured
/// <c>FallbackHtml</c> since Cap-300, but no partial ever passed it. With
/// <c>HttpBundleRegistryClient</c> still unwritten (ADR 0012), every
/// deploy without a local CDN resolved no bundle and every
/// <c>elementSyn*</c> block collapsed to an empty <c>aria-hidden</c> div:
/// the editor's content sat in the CMS, the page was server-rendered, and
/// both humans and crawlers saw nothing.
/// </para>
/// <para>
/// <b>The contract with the bundle.</b> This markup is progressive
/// enhancement, not a duplicate render. Custom Elements display their
/// children until the definition upgrades them, so the fallback is emitted
/// on <i>every</i> page load — CDN online or not. Every fragment has a
/// single root element carrying <c>data-syn-ssr-fallback="true"</c>; the
/// bundle <b>removes or replaces</b> <c>[data-syn-ssr-fallback]</c> when it
/// upgrades the host, and until it does, the <c>:defined</c> rules in
/// <c>wwwroot/css/syn-ssr-fallback.css</c> hide it so nothing
/// double-renders.
/// </para>
/// <para>
/// <b>COMPONER-NUNCA-HARDCODEAR.</b> Styling is expressed only through
/// <c>syn-ssr-*</c> classes; no inline colour, spacing or hex ever leaves
/// this class. Every label that is not editor-authored arrives as a
/// parameter — the caller resolves it from the uSync Dictionary — so no
/// human-readable copy is hardcoded here.
/// </para>
/// <para>
/// <b>Defensive by construction.</b> <c>itemsJson</c> is editor-authored
/// free text: malformed JSON degrades to "no fallback section"
/// (<c>null</c>) and never throws, because a Razor exception takes the
/// whole page down. Every interpolated value is HTML-escaped — the emitter
/// injects this string verbatim.
/// </para>
/// </remarks>
public static class SynHostFallbackBuilder
{
    /// <summary>Attribute the bundle looks for to remove/replace the SSR node.</summary>
    public const string MarkerAttribute = "data-syn-ssr-fallback";

    private const string Marker = " data-syn-ssr-fallback=\"true\"";
    private const string BaseClass = "syn-ssr-fallback";

    // ── Hero banner ──────────────────────────────────────────────────

    /// <summary>
    /// <c>elementSynHeroBanner</c> — title/subtitle/media/CTA.
    /// </summary>
    /// <param name="ariaLabel">Dictionary-resolved name for the section,
    /// used only when the editor left the title empty.</param>
    public static string? HeroBanner(
        string? title,
        string? subtitle,
        string? imageUrl,
        string? imageAlt,
        string? ctaLabel,
        string? ctaUrl,
        string? ariaLabel)
    {
        title = Clean(title);
        subtitle = Clean(subtitle);
        imageUrl = Clean(imageUrl);
        ctaLabel = Clean(ctaLabel);
        ctaUrl = Clean(ctaUrl);

        if (title is null && subtitle is null && imageUrl is null && ctaLabel is null)
            return null;

        var sb = new StringBuilder();
        sb.Append("<section class=\"").Append(BaseClass).Append(" syn-ssr-hero\"")
          .Append(Marker)
          .Append(AriaLabel(title ?? ariaLabel))
          .Append('>');

        if (imageUrl is not null)
        {
            sb.Append("<img class=\"syn-ssr-hero__media\" src=\"").Append(Esc(ImagenServida.Url(imageUrl, 1600) ?? imageUrl))
              .Append("\" alt=\"").Append(Esc(Clean(imageAlt) ?? title ?? string.Empty))
              .Append("\" />");
        }

        sb.Append("<div class=\"syn-ssr-hero__body\">");
        if (title is not null)
            sb.Append("<h2 class=\"syn-ssr-hero__title\">").Append(Esc(title)).Append("</h2>");
        if (subtitle is not null)
            sb.Append("<p class=\"syn-ssr-hero__subtitle\">").Append(Esc(subtitle)).Append("</p>");
        if (ctaLabel is not null && ctaUrl is not null)
        {
            sb.Append("<a class=\"syn-ssr-hero__cta\" href=\"").Append(Esc(ctaUrl)).Append("\">")
              .Append(Esc(ctaLabel)).Append("</a>");
        }
        sb.Append("</div></section>");
        return sb.ToString();
    }

    // ── FAQ section ──────────────────────────────────────────────────

    /// <summary>
    /// <c>elementSynFaqSection</c> — heading + <c>itemsJson</c> array of
    /// <c>{"question","answer"}</c> rendered as a definition list.
    /// </summary>
    public static string? FaqSection(
        string? heading,
        string? itemsJson,
        string? theme,
        string? ariaLabel)
    {
        var items = TryParseItems(itemsJson);
        if (items is null) return null;

        heading = Clean(heading);

        var sb = new StringBuilder();
        sb.Append("<section class=\"").Append(BaseClass).Append(" syn-ssr-faq")
          .Append(ThemeClass(theme)).Append('"')
          .Append(Marker)
          .Append(AriaLabel(heading ?? ariaLabel))
          .Append('>');

        if (heading is not null)
            sb.Append("<h2 class=\"syn-ssr-faq__heading\">").Append(Esc(heading)).Append("</h2>");

        sb.Append("<dl class=\"syn-ssr-faq__list\">");
        var rendered = 0;
        foreach (var item in items)
        {
            var question = Field(item, "question");
            var answer = Field(item, "answer");
            if (question is null && answer is null) continue;
            sb.Append("<dt class=\"syn-ssr-faq__question\">").Append(Esc(question ?? string.Empty)).Append("</dt>");
            sb.Append("<dd class=\"syn-ssr-faq__answer\">").Append(Esc(answer ?? string.Empty)).Append("</dd>");
            rendered++;
        }
        sb.Append("</dl></section>");

        return rendered == 0 ? null : sb.ToString();
    }

    // ── Feature grid ─────────────────────────────────────────────────

    /// <summary>
    /// <c>elementSynFeatureGrid</c> — heading + <c>itemsJson</c> array of
    /// <c>{"heading","body","icon"}</c>. The icon is intentionally dropped:
    /// icon names belong to the CDN bundle's sprite, not to the SSR shell.
    /// </summary>
    public static string? FeatureGrid(
        string? heading,
        string? itemsJson,
        string? columns,
        string? theme,
        string? ariaLabel)
    {
        var items = TryParseItems(itemsJson);
        if (items is null) return null;

        heading = Clean(heading);

        var sb = new StringBuilder();
        sb.Append("<section class=\"").Append(BaseClass).Append(" syn-ssr-features")
          .Append(ColumnsClass(columns)).Append(ThemeClass(theme)).Append('"')
          .Append(Marker)
          .Append(AriaLabel(heading ?? ariaLabel))
          .Append('>');

        if (heading is not null)
            sb.Append("<h2 class=\"syn-ssr-features__heading\">").Append(Esc(heading)).Append("</h2>");

        sb.Append("<ul class=\"syn-ssr-features__list\">");
        var rendered = 0;
        foreach (var item in items)
        {
            var itemHeading = Field(item, "heading") ?? Field(item, "title");
            var body = Field(item, "body");
            if (itemHeading is null && body is null) continue;
            sb.Append("<li class=\"syn-ssr-features__item\">");
            if (itemHeading is not null)
                sb.Append("<h3 class=\"syn-ssr-features__title\">").Append(Esc(itemHeading)).Append("</h3>");
            if (body is not null)
                sb.Append("<p class=\"syn-ssr-features__body\">").Append(Esc(body)).Append("</p>");
            sb.Append("</li>");
            rendered++;
        }
        sb.Append("</ul></section>");

        return rendered == 0 ? null : sb.ToString();
    }

    // ── Listado ──────────────────────────────────────────────────────

    /// <summary>
    /// <c>elementSynDataGrid</c> — las filas que armó el servidor (#196, tanda D): título (con su
    /// enlace si la fuente tiene página), etiqueta y datos. Es lo que se ve sin JavaScript y lo que
    /// indexa un buscador; el elemento, al hidratar, pinta las mismas filas como tarjetas.
    /// </summary>
    public static string? Listado(IReadOnlyList<FilaDelListado>? filas, string? ariaLabel)
    {
        if (filas is not { Count: > 0 }) return null;

        var sb = new StringBuilder();
        sb.Append("<section class=\"").Append(BaseClass).Append(" syn-ssr-listing\"")
          .Append(Marker)
          .Append(AriaLabel(ariaLabel))
          .Append("><ul class=\"syn-ssr-listing__list\">");
        foreach (var fila in filas)
        {
            sb.Append("<li class=\"syn-ssr-listing__item\"><h3 class=\"syn-ssr-listing__title\">");
            if (Clean(fila.Href) is { } href)
                sb.Append("<a href=\"").Append(Esc(href)).Append("\">").Append(Esc(fila.Title)).Append("</a>");
            else
                sb.Append(Esc(fila.Title));
            sb.Append("</h3>");
            if (Clean(fila.Badge) is { } badge)
                sb.Append("<p class=\"syn-ssr-listing__badge\">").Append(Esc(badge)).Append("</p>");
            if (fila.Specs is { Count: > 0 } datos)
            {
                sb.Append("<dl class=\"syn-ssr-listing__specs\">");
                foreach (var dato in datos)
                    sb.Append("<div><dt>").Append(Esc(dato.Label)).Append("</dt><dd>").Append(Esc(dato.Value)).Append("</dd></div>");
                sb.Append("</dl>");
            }
            sb.Append("</li>");
        }
        sb.Append("</ul></section>");
        return sb.ToString();
    }

    // ── Galería ──────────────────────────────────────────────────────

    /// <summary>
    /// <c>elementSynLightboxGallery</c> (D-016-Z1c): las miniaturas del contenido en la misma grilla que la app, cada una como
    /// enlace a su foto grande. Ocupa el sitio de la galería, que antes medía 0 hasta montar y, al crecer, empujaba lo de abajo
    /// fuera de la pantalla (CLS 0,117 a 1280×900 y 0,174 a 1280×1080 en /propiedades/propiedad/).
    /// </summary>
    public static string? Galeria(IReadOnlyList<LightboxGalleryImage>? imagenes, int? columnas, string? ariaLabel)
    {
        var validas = imagenes?.Where(i => UrlSegura(i.Src) is not null).ToList();
        if (validas is not { Count: > 0 }) return null;

        var cols = Math.Clamp(columnas ?? ColumnasDeLaGaleria, 1, 6);
        var sb = new StringBuilder();
        sb.Append("<ul class=\"").Append(BaseClass).Append(" syn-ssr-galeria\"").Append(Marker)
          .Append(" role=\"list\" data-columnas=\"").Append(cols.ToString(CultureInfo.InvariantCulture)).Append('"')
          .Append(AriaLabel(ariaLabel)).Append('>');
        foreach (var imagen in validas)
        {
            var grande = UrlSegura(imagen.Src)!;
            var miniatura = UrlSegura(imagen.Thumb) ?? grande;
            sb.Append("<li class=\"syn-ssr-galeria__item\"><a class=\"syn-ssr-galeria__miniatura\" href=\"").Append(Esc(grande)).Append("\">")
              .Append("<img class=\"syn-ssr-galeria__imagen\" src=\"").Append(Esc(miniatura)).Append("\" alt=\"").Append(Esc(Clean(imagen.Alt) ?? string.Empty))
              .Append("\" loading=\"lazy\" decoding=\"async\" /></a></li>");
        }
        sb.Append("</ul>");
        return sb.ToString();
    }

    /// <summary>Las columnas de la galería cuando el editor no las elige: las mismas que la app (<c>DEFAULT_COLUMNS</c>).</summary>
    public const int ColumnasDeLaGaleria = 3;

    // ── Formulario por pasos ─────────────────────────────────────────

    /// <summary>
    /// <c>elementSynFormStepper</c> (D-016-Z1c): el formulario como la app lo abre, con los pasos del contenido en su indicador
    /// y los campos del primero, y los botones del primer paso. Va <c>inert</c>: hasta que la app monta no se puede llenar,
    /// y lo que alguien escribiera ahí se perdería al hidratar.
    /// </summary>
    public static string? FormularioPorPasos(IReadOnlyList<PasoDelFormulario>? pasos, TextosDelFormulario textos)
    {
        ArgumentNullException.ThrowIfNull(textos);
        if (pasos is not { Count: > 0 }) return null;

        var sb = new StringBuilder();
        sb.Append("<div class=\"").Append(BaseClass).Append(" syn-ssr-pasos\"").Append(Marker).Append(" inert>");
        sb.Append("<ol class=\"syn-ssr-pasos__indicador\" role=\"list\">");
        for (var i = 0; i < pasos.Count; i++)
        {
            sb.Append(i == 0
                ? "<li class=\"syn-ssr-pasos__paso syn-ssr-pasos__paso--activo\" aria-current=\"step\">"
                : "<li class=\"syn-ssr-pasos__paso\">");
            sb.Append("<span class=\"syn-ssr-pasos__marca\" aria-hidden=\"true\">").Append((i + 1).ToString(CultureInfo.InvariantCulture))
              .Append("</span><span class=\"syn-ssr-pasos__rotulo\">").Append(Esc(pasos[i].Title)).Append("</span></li>");
        }
        sb.Append("</ol>");

        var primero = pasos[0];
        sb.Append("<div class=\"syn-ssr-pasos__panel\"><h3 class=\"syn-ssr-pasos__titulo\">").Append(Esc(primero.Title)).Append("</h3>");
        if (Clean(primero.Description) is { } descripcion)
            sb.Append("<p class=\"syn-ssr-pasos__descripcion\">").Append(Esc(descripcion)).Append("</p>");
        sb.Append("<div class=\"syn-ssr-pasos__campos\">");
        foreach (var campo in primero.Fields)
            Campo(sb, campo, textos);
        sb.Append("</div><div class=\"syn-ssr-pasos__acciones\">")
          .Append("<button type=\"button\" class=\"syn-ssr-pasos__boton syn-ssr-pasos__boton--fantasma\" disabled>").Append(Esc(textos.Atras)).Append("</button>")
          .Append("<button type=\"button\" class=\"syn-ssr-pasos__boton syn-ssr-pasos__boton--principal\">")
          .Append(Esc(pasos.Count == 1 ? textos.Enviar : textos.Siguiente)).Append("</button>")
          .Append("</div></div></div>");
        return sb.ToString();
    }

    private static void Campo(StringBuilder sb, CampoDelFormulario campo, TextosDelFormulario textos)
    {
        var tipo = campo.Type.ToLowerInvariant();
        var obligatorio = campo.Required ? "<span class=\"syn-ssr-pasos__obligatorio\" aria-hidden=\"true\">*</span>" : string.Empty;
        var id = "fs-ssr-" + Esc(campo.Name);
        if (tipo == "checkbox")
        {
            sb.Append("<div class=\"syn-ssr-pasos__campo syn-ssr-pasos__campo--casilla\"><label class=\"syn-ssr-pasos__casilla-rotulo\">")
              .Append("<input class=\"syn-ssr-pasos__casilla\" type=\"checkbox\" /><span class=\"syn-ssr-pasos__etiqueta\">")
              .Append(Esc(campo.Label)).Append(' ').Append(obligatorio).Append("</span></label>");
        }
        else
        {
            sb.Append("<div class=\"syn-ssr-pasos__campo\"><label class=\"syn-ssr-pasos__etiqueta\" for=\"").Append(id).Append("\">")
              .Append(Esc(campo.Label)).Append(' ').Append(obligatorio).Append("</label>");
            var placeholder = Clean(campo.Placeholder) is { } p ? " placeholder=\"" + Esc(p) + "\"" : string.Empty;
            switch (tipo)
            {
                case "textarea":
                    sb.Append("<textarea class=\"syn-ssr-pasos__control\" id=\"").Append(id).Append("\" rows=\"3\"").Append(placeholder).Append("></textarea>");
                    break;
                case "select":
                    sb.Append("<select class=\"syn-ssr-pasos__control\" id=\"").Append(id).Append("\"><option value=\"\" selected>")
                      .Append(Esc(Clean(campo.Placeholder) ?? textos.ElegirUnaOpcion)).Append("</option></select>");
                    break;
                default:
                    sb.Append("<input class=\"syn-ssr-pasos__control\" id=\"").Append(id).Append("\" type=\"")
                      .Append(Esc(TiposDeCampo.Contains(tipo) ? tipo : "text")).Append('"').Append(placeholder).Append(" />");
                    break;
            }
        }

        if (Clean(campo.HelpText) is { } ayuda)
            sb.Append("<small class=\"syn-ssr-pasos__ayuda\">").Append(Esc(ayuda)).Append("</small>");
        sb.Append("</div>");
    }

    private static readonly HashSet<string> TiposDeCampo = new(StringComparer.Ordinal)
    {
        "text", "email", "tel", "number", "date", "url", "password", "time", "datetime-local",
    };

    // ── Blogs: el inicio de la red ───────────────────────────────────

    /// <summary>
    /// <c>elementSynBlogs</c> en su inicio (D-012-V11, 012-blogs-social): el título del bloque y la primera página del
    /// feed, con los datos que la app va a pintar (los arma <c>RespaldoDeBlogs</c>). Es lo que se ve hasta que el bundle
    /// hidrata, y sin JavaScript; y ocupa el sitio de la app, que antes estaba vacío hasta montar y empujaba lo de abajo.
    /// </summary>
    /// <remarks>
    /// Cada publicación, como la tarjeta de la app: quién y cuándo, el título del artículo con su página (o el cuerpo
    /// como enlace, si no lleva título), el cuerpo, la imagen en su caja de 3:2 y las etiquetas. Sin reacciones ni
    /// acciones, que sin la app no hacen nada. La fecha sale con el patrón de mes y día de la cultura de la página.
    /// </remarks>
    public static string? Blogs(
        string? heading,
        string? subheading,
        IReadOnlyList<PublicacionDelRespaldo>? publicaciones,
        CultureInfo cultura)
    {
        ArgumentNullException.ThrowIfNull(cultura);
        heading = Clean(heading);
        subheading = Clean(subheading);
        var lista = (publicaciones ?? Array.Empty<PublicacionDelRespaldo>())
            .Where(p => Clean(p.Titulo) is not null || Clean(p.Cuerpo) is not null)
            .ToList();
        if (heading is null && lista.Count == 0) return null;

        var sb = new StringBuilder();
        sb.Append("<div class=\"").Append(BaseClass).Append(" syn-ssr-blogs\"").Append(Marker).Append('>');
        if (heading is not null || subheading is not null)
        {
            sb.Append("<header class=\"syn-ssr-blogs__head\">");
            if (heading is not null)
                sb.Append("<h1 class=\"syn-ssr-blogs__title\">").Append(Esc(heading)).Append("</h1>");
            if (subheading is not null)
                sb.Append("<p class=\"syn-ssr-blogs__sub\">").Append(Esc(subheading)).Append("</p>");
            sb.Append("</header>");
        }

        if (lista.Count > 0)
        {
            sb.Append("<ul class=\"syn-ssr-blogs__feed\">");
            foreach (var publicacion in lista)
                Publicacion(sb, publicacion, cultura);
            sb.Append("</ul>");
        }

        return sb.Append("</div>").ToString();
    }

    private static void Publicacion(StringBuilder sb, PublicacionDelRespaldo publicacion, CultureInfo cultura)
    {
        var titulo = Clean(publicacion.Titulo);
        var cuerpo = Clean(publicacion.Cuerpo);
        var pagina = UrlSegura(publicacion.Pagina);
        var fecha = publicacion.Fecha.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(publicacion.Fecha, DateTimeKind.Utc)
            : publicacion.Fecha.ToUniversalTime();

        sb.Append("<li><article class=\"syn-ssr-blogs__post\"><p class=\"syn-ssr-blogs__meta\">")
          .Append("<span class=\"syn-ssr-blogs__author\">").Append(Esc(Clean(publicacion.Autor) ?? string.Empty)).Append("</span>");
        if (Clean(publicacion.Alias)?.TrimStart('@') is { Length: > 0 } alias)
            sb.Append(" <span class=\"syn-ssr-blogs__handle\">@").Append(Esc(alias)).Append("</span>");
        sb.Append(" <time class=\"syn-ssr-blogs__time\" datetime=\"")
          .Append(fecha.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append("\">")
          .Append(Esc(fecha.ToString("m", cultura))).Append("</time></p>");

        if (titulo is not null)
        {
            sb.Append("<h2 class=\"syn-ssr-blogs__post-title\">");
            Enlace(sb, titulo, pagina);
            sb.Append("</h2>");
            if (cuerpo is not null)
                sb.Append("<p class=\"syn-ssr-blogs__body\">").Append(Esc(cuerpo)).Append("</p>");
        }
        else if (cuerpo is not null)
        {
            sb.Append("<p class=\"syn-ssr-blogs__body\">");
            Enlace(sb, cuerpo, pagina);
            sb.Append("</p>");
        }

        // Al ancho de la tarjeta y con la MISMA URL que la API de la app: tras hidratar no se vuelve a pedir (012-blogs-social).
        if (UrlSegura(publicacion.Imagen) is { } imagen)
            sb.Append("<img class=\"syn-ssr-blogs__media\" src=\"").Append(Esc(ImagenesDeBlogs.Portada(imagen) ?? imagen))
              .Append("\" alt=\"").Append(Esc(Clean(publicacion.TextoAlternativo) ?? string.Empty))
              .Append("\" loading=\"lazy\" decoding=\"async\">");

        var etiquetas = (publicacion.Etiquetas ?? Array.Empty<string>())
            .Select(e => Clean(e)?.TrimStart('#'))
            .Where(e => !string.IsNullOrEmpty(e))
            .ToList();
        if (etiquetas.Count > 0)
            sb.Append("<p class=\"syn-ssr-blogs__tags\">")
              .Append(string.Join(" ", etiquetas.Select(e => "#" + Esc(e!))))
              .Append("</p>");

        sb.Append("</article></li>");
    }

    private static void Enlace(StringBuilder sb, string texto, string? href)
    {
        if (href is null)
        {
            sb.Append(Esc(texto));
            return;
        }

        sb.Append("<a class=\"syn-ssr-blogs__link\" href=\"").Append(Esc(href)).Append("\">").Append(Esc(texto)).Append("</a>");
    }

    /// <summary>
    /// Una ruta del sitio o una URL http(s), como la acepta la app (<c>readPageUrl</c>); un <c>//otro.sitio</c>, un
    /// <c>javascript:</c> o cualquier otra cosa, nada.
    /// </summary>
    private static string? UrlSegura(string? url)
    {
        var limpia = Clean(url);
        if (limpia is null) return null;
        if (limpia[0] == '/')
            return limpia.Length > 1 && (limpia[1] == '/' || limpia[1] == '\\') ? null : limpia;

        return Uri.TryCreate(limpia, UriKind.Absolute, out var absoluta)
               && (absoluta.Scheme == Uri.UriSchemeHttp || absoluta.Scheme == Uri.UriSchemeHttps)
            ? limpia
            : null;
    }

    // ── Salud: el portal sin sesión ──────────────────────────────────

    /// <summary>Las secciones del portal del paciente, en el orden de la app (<c>PATIENT_NAV</c> de <c>ehr</c>).</summary>
    private static readonly string[] SeccionesDelPaciente =
        ["Inicio", "Mis citas", "Mensajes", "Resultados", "Medicamentos", "Mi salud", "Facturación"];

    /// <summary>
    /// <c>elementSynEhr</c> sin sesión (vuelta de valor de 003, con la receta de D-012-V11): el panel «Inicia sesión» del
    /// portal del paciente, el MISMO que la app pinta sin sesión (sus textos, su marco y su enlace a la entrada que vuelve a
    /// esta página). Ocupa el sitio de la app mientras llega el bundle: antes el elemento estaba vacío, y al montar empujaba
    /// lo de abajo (CLS 0,47 a 1280 px). Nunca lleva datos de nadie: sin sesión no hay de quién.
    /// </summary>
    /// <remarks>
    /// La marca, los perfiles y las secciones van como texto, sin botones (<c>aria-hidden</c>): sin la app no hacen nada, y
    /// están para que el panel quede en el mismo sitio cuando la app lo reemplace. Los textos son los de <c>ehr.html</c>.
    /// </remarks>
    /// <param name="volver">La ruta de esta página (con su consulta), a la que vuelve la entrada; sólo una ruta local.</param>
    /// <param name="esTituloDeLaPagina">El bloque es el título de la página (D-016-Y4): el del panel va en h1, no en h2.</param>
    public static string EhrSinSesion(string? volver, bool esTituloDeLaPagina = false)
    {
        var ruta = Clean(volver);
        var local = ruta is not null && ruta[0] == '/' && (ruta.Length == 1 || (ruta[1] != '/' && ruta[1] != '\\'));
        var entrada = local ? "/account/login?returnUrl=" + Uri.EscapeDataString(ruta!) : "/account/login";

        var sb = new StringBuilder();
        sb.Append("<div class=\"").Append(BaseClass).Append(" syn-ssr-ehr\"").Append(Marker).Append('>')
          .Append("<div class=\"syn-ssr-ehr__topbar\" aria-hidden=\"true\">")
          .Append("<span class=\"syn-ssr-ehr__brand\"><span class=\"syn-ssr-ehr__mark\">")
          .Append(IconoDelPortal("M12 5v14", "M5 12h14", 16)).Append("</span>")
          .Append("<span class=\"syn-ssr-ehr__clinic\">Clínica Synergos</span></span>")
          .Append("<span class=\"syn-ssr-ehr__toggle\">").Append(IconoDelPortal("M4 6h16", "M4 12h16M4 18h16", 20)).Append("</span>")
          .Append("<span class=\"syn-ssr-ehr__roles\"><span class=\"syn-ssr-ehr__role is-active\">Paciente</span>")
          .Append("<span class=\"syn-ssr-ehr__role\">Médico</span><span class=\"syn-ssr-ehr__role\">Enfermería</span></span>")
          .Append("</div><div class=\"syn-ssr-ehr__layout\">")
          .Append("<div class=\"syn-ssr-ehr__sidebar\" aria-hidden=\"true\"><p class=\"syn-ssr-ehr__sidebar-title\">Mi portal</p><ul>");
        for (var i = 0; i < SeccionesDelPaciente.Length; i++)
            sb.Append(i == 0 ? "<li class=\"is-active\">" : "<li>").Append(Esc(SeccionesDelPaciente[i])).Append("</li>");
        sb.Append("</ul></div><div class=\"syn-ssr-ehr__main\"><div class=\"syn-ssr-ehr__panel\">")
          .Append("<span class=\"syn-ssr-ehr__icon\" aria-hidden=\"true\">🔒</span>")
          .Append(esTituloDeLaPagina ? "<h1" : "<h2").Append(" class=\"syn-ssr-ehr__title\">Inicia sesión para ver tu historia clínica")
          .Append(esTituloDeLaPagina ? "</h1>" : "</h2>")
          .Append("<p class=\"syn-ssr-ehr__message\">Tu portal de salud es personal: lo abrimos con tu cuenta, nunca con datos de ejemplo.</p>")
          .Append("<a class=\"syn-ssr-ehr__action\" href=\"").Append(Esc(entrada)).Append("\">Iniciar sesión</a>")
          .Append("</div></div></div></div>");
        return sb.ToString();
    }

    /// <summary>Los dos íconos de trazo de <c>ehr.html</c> (la cruz de la marca y las líneas de «Menú»).</summary>
    private static string IconoDelPortal(string trazo, string otroTrazo, int lado)
        => $"<svg viewBox=\"0 0 24 24\" width=\"{lado}\" height=\"{lado}\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" "
           + $"stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\"><path d=\"{trazo}\"/><path d=\"{otroTrazo}\"/></svg>";

    // ── Media + text ─────────────────────────────────────────────────

    /// <summary>
    /// <c>elementSynMediaText</c> — figure plus prose, side by side.
    /// </summary>
    public static string? MediaText(
        string? heading,
        string? body,
        string? imageUrl,
        string? imageAlt,
        string? mediaPosition,
        string? theme,
        string? ariaLabel)
    {
        heading = Clean(heading);
        imageUrl = Clean(imageUrl);
        var paragraphs = Paragraphs(body);

        if (heading is null && imageUrl is null && paragraphs.Count == 0)
            return null;

        var sb = new StringBuilder();
        sb.Append("<section class=\"").Append(BaseClass).Append(" syn-ssr-media-text")
          .Append(MediaPositionClass(mediaPosition)).Append(ThemeClass(theme)).Append('"')
          .Append(Marker)
          .Append(AriaLabel(heading ?? ariaLabel))
          .Append('>');

        if (imageUrl is not null)
        {
            sb.Append("<figure class=\"syn-ssr-media-text__figure\">")
              .Append("<img class=\"syn-ssr-media-text__image\" src=\"").Append(Esc(ImagenServida.Url(imageUrl, 1200) ?? imageUrl))
              .Append("\" alt=\"").Append(Esc(Clean(imageAlt) ?? string.Empty)).Append("\" />")
              .Append("</figure>");
        }

        sb.Append("<div class=\"syn-ssr-media-text__body\">");
        if (heading is not null)
            sb.Append("<h2 class=\"syn-ssr-media-text__heading\">").Append(Esc(heading)).Append("</h2>");
        foreach (var paragraph in paragraphs)
            sb.Append("<p class=\"syn-ssr-media-text__text\">").Append(Esc(paragraph)).Append("</p>");
        sb.Append("</div></section>");
        return sb.ToString();
    }

    // ── Testimonials ─────────────────────────────────────────────────

    /// <summary>
    /// <c>elementSynTestimonialSection</c> — <c>itemsJson</c> array of
    /// <c>{"name","quote","role","avatarSrc"}</c>. <c>avatarSrc</c> is
    /// deliberately not rendered: it is a raw editor-typed URL and the
    /// fallback has no business fetching arbitrary remote images.
    /// </summary>
    public static string? TestimonialSection(
        string? heading,
        string? itemsJson,
        string? theme,
        string? ariaLabel)
    {
        var items = TryParseItems(itemsJson);
        if (items is null) return null;

        heading = Clean(heading);

        var sb = new StringBuilder();
        sb.Append("<section class=\"").Append(BaseClass).Append(" syn-ssr-testimonials")
          .Append(ThemeClass(theme)).Append('"')
          .Append(Marker)
          .Append(AriaLabel(heading ?? ariaLabel))
          .Append('>');

        if (heading is not null)
            sb.Append("<h2 class=\"syn-ssr-testimonials__heading\">").Append(Esc(heading)).Append("</h2>");

        sb.Append("<ul class=\"syn-ssr-testimonials__list\">");
        var rendered = 0;
        foreach (var item in items)
        {
            var quote = Field(item, "quote");
            var name = Field(item, "name");
            var role = Field(item, "role");
            if (quote is null && name is null) continue;

            sb.Append("<li class=\"syn-ssr-testimonials__item\">")
              .Append("<figure class=\"syn-ssr-testimonials__figure\">");
            if (quote is not null)
            {
                sb.Append("<blockquote class=\"syn-ssr-testimonials__quote\"><p>")
                  .Append(Esc(quote)).Append("</p></blockquote>");
            }
            if (name is not null || role is not null)
            {
                sb.Append("<figcaption class=\"syn-ssr-testimonials__attribution\">");
                if (name is not null)
                    sb.Append("<span class=\"syn-ssr-testimonials__name\">").Append(Esc(name)).Append("</span>");
                if (role is not null)
                    sb.Append("<span class=\"syn-ssr-testimonials__role\">").Append(Esc(role)).Append("</span>");
                sb.Append("</figcaption>");
            }
            sb.Append("</figure></li>");
            rendered++;
        }
        sb.Append("</ul></section>");

        return rendered == 0 ? null : sb.ToString();
    }

    // ── Animated quote ───────────────────────────────────────────────

    /// <summary>
    /// <c>elementSynQuoteAnimated</c> — the animation is the bundle's job;
    /// the fallback is the quote itself, statically.
    /// </summary>
    public static string? QuoteAnimated(string? quote, string? attribution)
    {
        quote = Clean(quote);
        attribution = Clean(attribution);
        if (quote is null && attribution is null) return null;

        var sb = new StringBuilder();
        sb.Append("<figure class=\"").Append(BaseClass).Append(" syn-ssr-quote\"").Append(Marker).Append('>');
        if (quote is not null)
        {
            sb.Append("<blockquote class=\"syn-ssr-quote__text\"><p>")
              .Append(Esc(quote)).Append("</p></blockquote>");
        }
        if (attribution is not null)
        {
            sb.Append("<figcaption class=\"syn-ssr-quote__attribution\">")
              .Append(Esc(attribution)).Append("</figcaption>");
        }
        sb.Append("</figure>");
        return sb.ToString();
    }

    // ── Stat ticker ──────────────────────────────────────────────────

    /// <summary>
    /// <c>elementSynStatTicker</c> — the count-up is the bundle's job; the
    /// fallback shows the final figure with its label.
    /// </summary>
    public static string? StatTicker(
        string? statValue,
        string? statLabel,
        string? statPrefix,
        string? statSuffix)
    {
        statValue = Clean(statValue);
        statLabel = Clean(statLabel);
        statPrefix = Clean(statPrefix);
        statSuffix = Clean(statSuffix);
        if (statValue is null && statLabel is null) return null;

        var sb = new StringBuilder();
        sb.Append("<figure class=\"").Append(BaseClass).Append(" syn-ssr-stat\"").Append(Marker).Append('>');
        if (statValue is not null)
        {
            sb.Append("<p class=\"syn-ssr-stat__value\">");
            if (statPrefix is not null)
                sb.Append("<span class=\"syn-ssr-stat__affix\">").Append(Esc(statPrefix)).Append("</span>");
            sb.Append(Esc(statValue));
            if (statSuffix is not null)
                sb.Append("<span class=\"syn-ssr-stat__affix\">").Append(Esc(statSuffix)).Append("</span>");
            sb.Append("</p>");
        }
        if (statLabel is not null)
            sb.Append("<figcaption class=\"syn-ssr-stat__label\">").Append(Esc(statLabel)).Append("</figcaption>");
        sb.Append("</figure>");
        return sb.ToString();
    }

    // ── KPI card ─────────────────────────────────────────────────────

    /// <summary>
    /// <c>elementSynKpiCard</c> — label/value as a definition list plus the
    /// trend line.
    /// </summary>
    /// <param name="trendLabel">Dictionary-resolved wording for the trend
    /// (<c>up</c> / <c>down</c> / <c>flat</c>). Without it the arrow would
    /// be pure decoration and the trend unreadable by a screen reader, so
    /// the trend line is skipped when the caller supplies nothing.</param>
    public static string? KpiCard(
        string? kpiLabel,
        string? kpiValue,
        string? kpiTrend,
        string? kpiDelta,
        string? kpiPeriod,
        string? trendLabel)
    {
        kpiLabel = Clean(kpiLabel);
        kpiValue = Clean(kpiValue);
        kpiDelta = Clean(kpiDelta);
        kpiPeriod = Clean(kpiPeriod);
        trendLabel = Clean(trendLabel);
        if (kpiLabel is null && kpiValue is null) return null;

        var trend = TrendKey(kpiTrend);

        var sb = new StringBuilder();
        sb.Append("<div class=\"").Append(BaseClass).Append(" syn-ssr-kpi\"").Append(Marker).Append('>');
        sb.Append("<dl class=\"syn-ssr-kpi__list\">");
        if (kpiLabel is not null)
            sb.Append("<dt class=\"syn-ssr-kpi__label\">").Append(Esc(kpiLabel)).Append("</dt>");
        if (kpiValue is not null)
            sb.Append("<dd class=\"syn-ssr-kpi__value\">").Append(Esc(kpiValue)).Append("</dd>");
        sb.Append("</dl>");

        if (trendLabel is not null || kpiDelta is not null || kpiPeriod is not null)
        {
            sb.Append("<p class=\"syn-ssr-kpi__trend");
            if (trend is not null) sb.Append(" syn-ssr-kpi__trend--").Append(trend);
            sb.Append("\">");
            if (trendLabel is not null)
                sb.Append("<span class=\"syn-ssr-kpi__trend-label\">").Append(Esc(trendLabel)).Append("</span>");
            if (kpiDelta is not null)
                sb.Append("<span class=\"syn-ssr-kpi__delta\">").Append(Esc(kpiDelta)).Append("</span>");
            if (kpiPeriod is not null)
                sb.Append("<span class=\"syn-ssr-kpi__period\">").Append(Esc(kpiPeriod)).Append("</span>");
            sb.Append("</p>");
        }

        sb.Append("</div>");
        return sb.ToString();
    }

    /// <summary>
    /// Normalises the <c>DTSelectKpiTrend</c> value to the closed set the
    /// CSS modifiers cover. Anything else yields <c>null</c> so an unknown
    /// value never leaks into a class name.
    /// </summary>
    public static string? TrendKey(string? kpiTrend) => Clean(kpiTrend)?.ToLowerInvariant() switch
    {
        "up" => "up",
        "down" => "down",
        "flat" => "flat",
        _ => null,
    };

    // ── Internals ────────────────────────────────────────────────────

    /// <summary>
    /// Parses an editor-authored <c>itemsJson</c> blob into flat string
    /// maps. Returns <c>null</c> — never throws — when the blob is empty,
    /// malformed, not an array, or carries no usable object.
    /// </summary>
    public static IReadOnlyList<IReadOnlyDictionary<string, string>>? TryParseItems(string? itemsJson)
    {
        if (string.IsNullOrWhiteSpace(itemsJson)) return null;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(itemsJson);
        }
        catch (JsonException)
        {
            return null;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

            var list = new List<IReadOnlyDictionary<string, string>>();
            foreach (var element in doc.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) continue;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in element.EnumerateObject())
                {
                    var value = property.Value.ValueKind switch
                    {
                        JsonValueKind.String => property.Value.GetString(),
                        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False
                            => property.Value.ToString(),
                        _ => null,
                    };
                    if (!string.IsNullOrWhiteSpace(value)) map[property.Name] = value!.Trim();
                }
                if (map.Count > 0) list.Add(map);
            }

            return list.Count == 0 ? null : list;
        }
    }

    /// <summary>Splits a plain-text body into paragraphs (blank-line agnostic).</summary>
    public static IReadOnlyList<string> Paragraphs(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return Array.Empty<string>();
        var stripped = body.Replace("\r\n", "\n").Replace('\r', '\n');
        return stripped
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
    }

    private static string? Field(IReadOnlyDictionary<string, string> item, string key) =>
        item.TryGetValue(key, out var value) ? Clean(value) : null;

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string AriaLabel(string? label) =>
        label is null ? string.Empty : $" aria-label=\"{Esc(label)}\"";

    private static string ThemeClass(string? theme) => Clean(theme)?.ToLowerInvariant() switch
    {
        "dark" => " syn-ssr-fallback--theme-dark",
        "light" => " syn-ssr-fallback--theme-light",
        _ => string.Empty,
    };

    private static string MediaPositionClass(string? position) =>
        Clean(position)?.ToLowerInvariant() == "right"
            ? " syn-ssr-media-text--media-right"
            : " syn-ssr-media-text--media-left";

    private static string ColumnsClass(string? columns) => Clean(columns) switch
    {
        "1" => " syn-ssr-features--cols-1",
        "2" => " syn-ssr-features--cols-2",
        "3" => " syn-ssr-features--cols-3",
        "4" => " syn-ssr-features--cols-4",
        _ => string.Empty,
    };

    /// <summary>
    /// El h1 sólo-lectores de una pieza que es el título de la página (D-016-Y4), mientras llega su bundle: así la página
    /// tiene su h1 también antes de hidratar. Va dentro del respaldo, que la pieza quita al montar, y ahí pone el suyo.
    /// </summary>
    /// <param name="texto">El título del bloque; vacío, no hay respaldo.</param>
    public static string? TituloDeLaPagina(string? texto)
    {
        var limpio = Clean(texto);
        return limpio is null
            ? null
            : "<div class=\"" + BaseClass + " syn-ssr-titulo\"" + Marker + "><h1 class=\"syn-sr-only\">" + Esc(limpio) + "</h1></div>";
    }

    private static string Esc(string value) =>
        value.Replace("&", "&amp;")
             .Replace("<", "&lt;")
             .Replace(">", "&gt;")
             .Replace("\"", "&quot;")
             .Replace("'", "&#39;");
}

/// <summary>
/// Una publicación del feed tal como la pinta la reserva de Blogs (<see cref="SynHostFallbackBuilder.Blogs"/>).
/// </summary>
/// <param name="Autor">El nombre con que sale quien la firma: su cara pública si es un miembro, nunca su correo.</param>
/// <param name="Alias">Su alias, sin <c>@</c>.</param>
/// <param name="Fecha">Cuándo se publicó (UTC).</param>
/// <param name="Titulo">El título, sólo si es un artículo del CMS; lo de un miembro no lleva.</param>
/// <param name="Cuerpo">El cuerpo, o el resumen de un artículo.</param>
/// <param name="Pagina">La página del artículo, si la tiene.</param>
/// <param name="Imagen">La imagen, si la lleva.</param>
/// <param name="TextoAlternativo">Su texto alternativo.</param>
/// <param name="Etiquetas">Las etiquetas del cuerpo, sin <c>#</c>.</param>
public sealed record PublicacionDelRespaldo(
    string Autor,
    string? Alias,
    DateTime Fecha,
    string? Titulo,
    string? Cuerpo,
    string? Pagina,
    string? Imagen,
    string? TextoAlternativo,
    IReadOnlyList<string> Etiquetas);

/// <summary>Los textos del formulario por pasos, del diccionario (<c>Form.*</c>), los mismos que lee la app.</summary>
public sealed record TextosDelFormulario(string Atras, string Siguiente, string Enviar, string ElegirUnaOpcion);
