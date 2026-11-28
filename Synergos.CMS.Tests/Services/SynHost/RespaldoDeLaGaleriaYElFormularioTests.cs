using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.SynHost;
using Synergos.CMS.Web.Services;
using Synergos.CMS.Web.Services.SynHost;

namespace Synergos.CMS.Tests.Services.SynHost;

/// <summary>
/// La galería y el formulario por pasos ocupan su sitio desde el SSR (D-016-Z1c): antes medían 0 hasta montar y la galería,
/// al crecer, empujaba lo de abajo fuera de la pantalla. El respaldo tiene la forma real: las fotos y los pasos del
/// contenido.
/// </summary>
public sealed class RespaldoDeLaGaleriaYElFormularioTests
{
    private static readonly TextosDelFormulario Textos = new("Atrás", "Siguiente", "Enviar", "Selecciona una opción");

    [Fact]
    public void La_galeria_pinta_cada_foto_del_contenido_como_enlace_a_la_grande_con_su_miniatura()
    {
        var html = SynHostFallbackBuilder.Galeria(
        [
            new LightboxGalleryImage("/media/a.jpg?width=1600", "/media/a.jpg?width=400", "Sala"),
            new LightboxGalleryImage("/media/b.jpg?width=1600", null, "Cocina"),
        ], columnas: 4, "Galería de imágenes")!;

        Assert.Contains("data-syn-ssr-fallback=\"true\"", html, StringComparison.Ordinal);
        Assert.Contains("data-columnas=\"4\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Galería de imágenes\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/media/a.jpg?width=1600\"><img class=\"syn-ssr-galeria__imagen\" src=\"/media/a.jpg?width=400\" alt=\"Sala\"", html, StringComparison.Ordinal);
        // Sin miniatura, la grande.
        Assert.Contains("src=\"/media/b.jpg?width=1600\" alt=\"Cocina\"", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "3")]
    [InlineData(0, "1")]
    [InlineData(9, "6")]
    public void Las_columnas_son_las_de_la_app_de_1_a_6_y_3_si_el_editor_no_las_elige(int? columnas, string esperadas)
    {
        var html = SynHostFallbackBuilder.Galeria([new LightboxGalleryImage("/media/a.jpg")], columnas, null)!;

        Assert.Contains($"data-columnas=\"{esperadas}\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Sin_fotos_validas_no_hay_respaldo()
    {
        Assert.Null(SynHostFallbackBuilder.Galeria([], 3, null));
        Assert.Null(SynHostFallbackBuilder.Galeria([new LightboxGalleryImage("javascript:alert(1)")], 3, null));
    }

    [Fact]
    public void El_formulario_pinta_sus_pasos_y_los_campos_del_primero_sin_dejarse_llenar()
    {
        var html = SynHostFallbackBuilder.FormularioPorPasos(
        [
            new PasoDelFormulario("Tus datos",
            [
                new CampoDelFormulario("nombre", "Nombre", "text", Required: true, Placeholder: "Tu nombre"),
                new CampoDelFormulario("interes", "Interés", "select", Options: ["Comprar", "Arrendar"]),
                new CampoDelFormulario("acepto", "Acepto el tratamiento de datos", "checkbox"),
            ], "Para contactarte."),
            new PasoDelFormulario("La visita", [new CampoDelFormulario("fecha", "Fecha", "date")]),
        ], Textos)!;

        Assert.Contains(" inert>", html, StringComparison.Ordinal);
        Assert.Contains("aria-current=\"step\"><span class=\"syn-ssr-pasos__marca\" aria-hidden=\"true\">1</span><span class=\"syn-ssr-pasos__rotulo\">Tus datos</span>", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"syn-ssr-pasos__rotulo\">La visita</span>", html, StringComparison.Ordinal);
        Assert.Contains("<h3 class=\"syn-ssr-pasos__titulo\">Tus datos</h3><p class=\"syn-ssr-pasos__descripcion\">Para contactarte.</p>", html, StringComparison.Ordinal);
        Assert.Contains("type=\"text\" placeholder=\"Tu nombre\"", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"\" selected>Selecciona una opción</option>", html, StringComparison.Ordinal);
        Assert.Contains("type=\"checkbox\"", html, StringComparison.Ordinal);
        // Sólo el primer paso: los campos del segundo no se pintan.
        Assert.DoesNotContain("type=\"date\"", html, StringComparison.Ordinal);
        Assert.Contains(">Siguiente</button>", html, StringComparison.Ordinal);
        Assert.Contains("disabled>Atrás</button>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Con_un_solo_paso_el_boton_es_enviar_y_un_tipo_raro_se_pinta_como_texto()
    {
        var html = SynHostFallbackBuilder.FormularioPorPasos(
            [new PasoDelFormulario("Contacto", [new CampoDelFormulario("x", "X", "\" onfocus=\"a")])], Textos)!;

        Assert.Contains(">Enviar</button>", html, StringComparison.Ordinal);
        Assert.Contains("type=\"text\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("onfocus", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Los_resolutores_entregan_el_respaldo_con_los_textos_del_diccionario()
    {
        var galeria = new LightboxGalleryResolutor(
                ElementoFalso.Fallback,
                NullLogger<LightboxGalleryResolutor>.Instance,
                ElementoFalso.Diccionario(("Gallery.Aria", "Fotos del inmueble")))
            .Resolver(ElementoFalso.Con(("imagesJson", "[{\"fullUrl\":\"/media/a.jpg\",\"alt\":\"Sala\"}]")));

        var negocio = Substitute.For<INegocioDelSitio<NegocioDeFormStepper>>();
        negocio.Actual().Returns(new NegocioDeFormStepper("/api/forms"));
        var paso = ElementoFalso.DeTipo("elementFormStep",
            ("stepTitle", "Tus datos"),
            ("fields", ElementoFalso.Lista(ElementoFalso.DeTipo("elementFormField", ("fieldName", "nombre"), ("fieldLabel", "Nombre"), ("fieldType", "text")))));
        var formulario = new FormStepperResolutor(
                ElementoFalso.Fallback,
                negocio,
                Options.Create(new FormsSettings()),
                NullLogger<FormStepperResolutor>.Instance,
                ElementoFalso.Diccionario(("Form.Submit", "Send")))
            .Resolver(ElementoFalso.Con(("steps", ElementoFalso.Lista(paso))));

        Assert.Contains("aria-label=\"Fotos del inmueble\"", galeria.RespaldoHtml, StringComparison.Ordinal);
        Assert.Contains("alt=\"Sala\"", galeria.RespaldoHtml, StringComparison.Ordinal);
        Assert.Contains(">Send</button>", formulario.RespaldoHtml, StringComparison.Ordinal);
    }
}
