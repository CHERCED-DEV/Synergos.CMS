using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Synergos.CMS.Interfaces;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Web.Common.Controllers;

namespace Synergos.CMS.Web.Controllers;

/// <summary>
/// La página de una habitación (006, vuelta 5, D-006-P5 D1): el nodo <c>stayRoom</c>, hijo de su estadía, tiene su URL
/// (<c>/viajes/&lt;estadía&gt;/&lt;habitación&gt;/</c>) y no tiene plantilla; este controlador del tipo la pinta con
/// <c>Views/StayRoomPage.cshtml</c>, como <see cref="StayListingController"/> pinta la de la estadía.
/// </summary>
/// <remarks>
/// La habitación se pinta sólo si la sirve la fuente, es decir, si su estadía la vende (D-REL-2). Si no, 404: una página
/// de una habitación que nadie puede reservar sería una que miente.
/// </remarks>
public sealed class StayRoomController : RenderController
{
    /// <summary>La vista de la página de una habitación.</summary>
    public const string Vista = "~/Views/StayRoomPage.cshtml";

    /// <summary>La clave de <c>ViewData</c> con la habitación que pinta la vista.</summary>
    public const string Clave = "habitacion";

    private readonly ICatalogSource<StayRoomDetail> _habitaciones;

    public StayRoomController(
        ILogger<StayRoomController> logger,
        ICompositeViewEngine compositeViewEngine,
        IUmbracoContextAccessor umbracoContextAccessor,
        ICatalogSource<StayRoomDetail> habitaciones)
        : base(logger, compositeViewEngine, umbracoContextAccessor)
    {
        _habitaciones = habitaciones;
    }

    public override IActionResult Index()
    {
        // La fuente lee el caché publicado y contesta en el acto: Index es síncrono por contrato de RenderController.
        var habitacion = Habitacion(
            _habitaciones.GetAllAsync(cancellationToken: HttpContext.RequestAborted).GetAwaiter().GetResult(),
            CurrentPage?.Url());
        if (habitacion is null)
        {
            return NotFound();
        }

        ViewData[Clave] = habitacion;
        return View(Vista, CurrentPage);
    }

    /// <summary>La habitación de la página con <paramref name="url"/>, si la fuente la sirve; si no, null (404).</summary>
    public static StayRoomDetail? Habitacion(IEnumerable<StayRoomDetail> habitaciones, string? url)
    {
        ArgumentNullException.ThrowIfNull(habitaciones);
        return string.IsNullOrWhiteSpace(url) || url == "#"
            ? null
            : habitaciones.FirstOrDefault(h => string.Equals(h.Url, url, StringComparison.OrdinalIgnoreCase));
    }
}
