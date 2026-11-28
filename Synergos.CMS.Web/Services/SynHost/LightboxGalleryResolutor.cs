using System.Globalization;
using Synergos.CMS.Interfaces.SynHost;
using Umbraco.Cms.Core.Dictionary;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace Synergos.CMS.Web.Services.SynHost;

/// <summary><c>elementSynLightboxGallery</c> → <see cref="LightboxGalleryProps"/>.</summary>
/// <remarks>
/// Parsea en el servidor el JSON de imágenes: <c>fullUrl</c>/<c>thumbUrl</c> salen como
/// <c>src</c>/<c>thumb</c>. Las columnas viajan como número.
/// </remarks>
public sealed class LightboxGalleryResolutor : IResolutorSynHost<LightboxGalleryProps>
{
    private readonly IPublishedValueFallback _fallback;
    private readonly ILogger<LightboxGalleryResolutor> _log;
    private readonly ICultureDictionaryFactory? _diccionarios;

    public LightboxGalleryResolutor(
        IPublishedValueFallback fallback,
        ILogger<LightboxGalleryResolutor> log,
        ICultureDictionaryFactory? diccionarios = null)
    {
        _fallback = fallback;
        _log = log;
        _diccionarios = diccionarios;
    }

    public ElementoResuelto<LightboxGalleryProps> Resolver(IPublishedElement elemento)
    {
        var editor = new LectorDelEditor(elemento, _fallback, _log);
        var props = new LightboxGalleryProps(
            Images: Imagenes(editor),
            Columns: editor.EnteroPositivo("columns"));

        // D-016-Z1c: las mismas fotos en la grilla de la app, para que la galería no mida 0 hasta montar.
        var diccionario = _diccionarios?.CreateDictionary(CultureInfo.CurrentUICulture);
        var aria = diccionario?["Gallery.Aria"] is { Length: > 0 } a && a != "Gallery.Aria" ? a : "Galería de imágenes";
        return new ElementoResuelto<LightboxGalleryProps>(
            props,
            RespaldoHtml: SynHostFallbackBuilder.Galeria(props.Images, props.Columns, aria));
    }

    private static IReadOnlyList<LightboxGalleryImage>? Imagenes(LectorDelEditor editor)
    {
        var lista = editor.ListaJson("imagesJson", editor.Texto("imagesJson"));
        if (lista is null)
        {
            return null;
        }

        var imagenes = new List<LightboxGalleryImage>();
        foreach (var entrada in lista)
        {
            var grande = LectorDelEditor.Cadena(entrada, "fullUrl");
            if (grande is null)
            {
                editor.NoEsValido("imagesJson", entrada.GetRawText(), "una imagen con fullUrl");
                continue;
            }

            imagenes.Add(new LightboxGalleryImage(
                ImagenServida.Url(grande, 1600)!,
                ImagenServida.Url(LectorDelEditor.Cadena(entrada, "thumbUrl"), 400),
                LectorDelEditor.Cadena(entrada, "alt"),
                LectorDelEditor.Cadena(entrada, "caption")));
        }

        return imagenes.Count > 0 ? imagenes : null;
    }
}
