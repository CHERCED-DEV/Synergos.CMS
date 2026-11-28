using Synergos.CMS.Web.Services;
using Umbraco.Cms.Core.Composing;

namespace Synergos.CMS.Web.Composers;

/// <summary>La página no encontrada de cada sitio (D-016-Z2): el último recurso del enrutado de Umbraco.</summary>
public sealed class PaginaNoEncontradaComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.SetContentLastChanceFinder<PaginaNoEncontrada>();
}
