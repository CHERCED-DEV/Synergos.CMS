using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Web.Common.Controllers;

namespace Synergos.CMS.Web.Controllers;

/// <summary>
/// La página de una estadía del catálogo (006-viajes-hoteles, vuelta 3, D1 = A): el nodo <c>stayListing</c> ya tiene su URL
/// (<c>/viajes/&lt;estadía&gt;/</c>) y no tiene plantilla; este controlador del tipo (route hijacking, como
/// <see cref="PageBaseController"/>) la pinta con <c>Views/StayPage.cshtml</c>. No toca los nodos: una estadía nueva tiene
/// página sola. Y sin plantilla el nodo no es «página» para el menú (<c>NavegacionDelSitio.EsPagina</c>), así que las
/// estadías no se cuelan en la cabecera.
/// </summary>
public sealed class StayListingController : RenderController
{
    /// <summary>La vista de la página de una estadía.</summary>
    public const string Vista = "~/Views/StayPage.cshtml";

    public StayListingController(
        ILogger<StayListingController> logger,
        ICompositeViewEngine compositeViewEngine,
        IUmbracoContextAccessor umbracoContextAccessor)
        : base(logger, compositeViewEngine, umbracoContextAccessor)
    {
    }

    public override IActionResult Index() => View(Vista, CurrentPage);
}
