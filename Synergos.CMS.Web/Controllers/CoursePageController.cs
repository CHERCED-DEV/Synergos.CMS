using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Web.Common.Controllers;

namespace Synergos.CMS.Web.Controllers;

/// <summary>
/// La página de un curso de Educación (D-001-E1, D1 = A): el nodo <c>coursePage</c> ya tiene su URL
/// (<c>/educacion/&lt;curso&gt;/</c>) y no tiene plantilla; este controlador del tipo la pinta con
/// <c>Views/CoursePage.cshtml</c>, como <see cref="StayListingController"/> pinta la estadía. No toca los nodos: un curso
/// nuevo del editor tiene página solo. El sitemap la cuenta porque el tipo está en
/// <see cref="Services.PaginasDeUnControlador"/>; el menú no, porque sigue con la plantilla.
/// </summary>
public sealed class CoursePageController : RenderController
{
    /// <summary>La vista de la página de un curso.</summary>
    public const string Vista = "~/Views/CoursePage.cshtml";

    public CoursePageController(
        ILogger<CoursePageController> logger,
        ICompositeViewEngine compositeViewEngine,
        IUmbracoContextAccessor umbracoContextAccessor)
        : base(logger, compositeViewEngine, umbracoContextAccessor)
    {
    }

    public override IActionResult Index() => View(Vista, CurrentPage);
}
