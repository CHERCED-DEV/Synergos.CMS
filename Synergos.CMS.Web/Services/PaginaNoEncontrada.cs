using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;

namespace Synergos.CMS.Web.Services;

/// <summary>
/// La página no encontrada de cada sitio (D-016-Z2): cuando ninguna ruta casa, en vez de la página de desarrollo de
/// Umbraco (en inglés y sin el sitio), pinta la RAÍZ del sitio de la ruta pedida con la plantilla <c>Error404</c> y estado
/// 404. Sin dominios por sitio, el sitio sale del primer segmento de la ruta (<c>/tienda/…</c> → Tienda); sin sitio, la
/// raíz de la plataforma.
/// </summary>
public sealed class PaginaNoEncontrada : IContentLastChanceFinder
{
    public const string Plantilla = "Error404";
    private const string SitioAlias = "siteRoot";

    private readonly IUmbracoContextAccessor _contexto;
    private readonly IFileService _archivos;
    private readonly IPublishedUrlProvider _urls;

    public PaginaNoEncontrada(IUmbracoContextAccessor contexto, IFileService archivos, IPublishedUrlProvider urls)
    {
        _contexto = contexto;
        _archivos = archivos;
        _urls = urls;
    }

    public Task<bool> TryFindContent(IPublishedRequestBuilder request)
    {
        if (!_contexto.TryGetUmbracoContext(out var umbraco) || umbraco.Content is null
            || _archivos.GetTemplate(Plantilla) is not { } plantilla)
        {
            return Task.FromResult(false);
        }

        var raices = umbraco.Content.GetAtRoot().ToList();
        var sitios = raices.SelectMany(r => r.DescendantsOrSelfOfType(SitioAlias)).Select(s => (_urls.GetUrl(s), s));
        var sitio = SitioDeLaRuta(request.Uri.AbsolutePath, sitios) ?? raices.FirstOrDefault();
        if (sitio is null)
        {
            return Task.FromResult(false);
        }

        request.SetPublishedContent(sitio);
        request.SetTemplate(plantilla);
        request.SetIs404();
        return Task.FromResult(true);
    }

    /// <summary>El sitio cuya URL es el primer segmento de la ruta (<c>/tienda/no-existe/</c> → el de <c>/tienda/</c>).</summary>
    public static T? SitioDeLaRuta<T>(string? ruta, IEnumerable<(string Url, T Sitio)> sitios)
        where T : class
    {
        var primero = Uri.UnescapeDataString(ruta ?? string.Empty).Trim('/').Split('/')[0];
        if (primero.Length == 0)
        {
            return null;
        }

        return sitios.FirstOrDefault(s => string.Equals(s.Url?.Trim('/'), primero, StringComparison.OrdinalIgnoreCase)).Sitio;
    }
}
