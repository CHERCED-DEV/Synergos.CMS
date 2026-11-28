using Microsoft.Extensions.Options;
using System.Globalization;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.SynHost;
using Umbraco.Cms.Core.Dictionary;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace Synergos.CMS.Web.Services.SynHost;

/// <summary>
/// <c>elementSynFormStepper</c> → <see cref="FormStepperProps"/>: los pasos y los campos del
/// formulario, su clave, y dónde y cómo se envía para el sitio de la petición (ADR 0137).
/// </summary>
/// <remarks>
/// Los campos son <c>elementFormField</c>, los mismos de <c>elementFormContainer</c>, y se leen con
/// sus mismas reglas que <see cref="UmbracoFormDefinitionReader"/>: un campo sin nombre o sin
/// etiqueta no se pinta, y el servidor tampoco lo exige. Lo que se muestra y lo que se comprueba
/// salen de la misma definición.
/// </remarks>
public sealed class FormStepperResolutor : IResolutorSynHost<FormStepperProps>
{
    private readonly IPublishedValueFallback _fallback;
    private readonly INegocioDelSitio<NegocioDeFormStepper> _negocio;
    private readonly IOptions<FormsSettings> _formularios;
    private readonly ILogger<FormStepperResolutor> _log;
    private readonly ICultureDictionaryFactory? _diccionarios;

    public FormStepperResolutor(
        IPublishedValueFallback fallback,
        INegocioDelSitio<NegocioDeFormStepper> negocio,
        IOptions<FormsSettings> formularios,
        ILogger<FormStepperResolutor> log,
        ICultureDictionaryFactory? diccionarios = null)
    {
        _fallback = fallback;
        _negocio = negocio;
        _formularios = formularios;
        _log = log;
        _diccionarios = diccionarios;
    }

    public ElementoResuelto<FormStepperProps> Resolver(IPublishedElement elemento)
    {
        var editor = new LectorDelEditor(elemento, _fallback, _log);

        var pasos = editor.Bloques("steps")
            .Select(Paso)
            .OfType<PasoDelFormulario>()
            .ToList();

        var formKey = editor.Texto("formInternalKey");
        return new ElementoResuelto<FormStepperProps>(
            new FormStepperProps(
                FormKey: formKey,
                Steps: pasos.Count > 0 ? pasos : null,
                AllowSkip: editor.Interruptor("allowSkip") ? true : null,
                ApiBase: _negocio.Actual().ApiBase,
                HoneypotField: _formularios.Value.HoneypotFieldName,
                // D-016-C24: sólo el formulario que lo declara toma campos de la dirección (Synergos:Forms:CamposDesdeLaDireccion).
                PrefillFromQuery: _formularios.Value.CamposDesdeLaDireccionDe(formKey)),
            // D-016-Z1c: el formulario como la app lo abre, para que no mida 0 hasta montar.
            RespaldoHtml: SynHostFallbackBuilder.FormularioPorPasos(pasos.Count > 0 ? pasos : null, Textos()));
    }

    /// <summary>Los textos de la app (<c>Form.*</c>), del diccionario; sin traducción, los mismos respaldos que ella.</summary>
    private TextosDelFormulario Textos()
    {
        var diccionario = _diccionarios?.CreateDictionary(CultureInfo.CurrentUICulture);
        string Rotulo(string clave, string respaldo)
            => diccionario?[clave] is { Length: > 0 } texto && texto != clave ? texto : respaldo;
        return new TextosDelFormulario(
            Atras: Rotulo("Form.Actions.Back", "Atrás"),
            Siguiente: Rotulo("Form.Actions.Next", "Siguiente"),
            Enviar: Rotulo("Form.Submit", "Enviar"),
            ElegirUnaOpcion: Rotulo("Form.Placeholders.SelectOption", "Selecciona una opción"));
    }

    /// <summary>Un paso con título y al menos un campo; si no, no se pinta.</summary>
    private static PasoDelFormulario? Paso(LectorDelEditor paso)
    {
        var titulo = paso.Texto("stepTitle");
        var campos = paso.Bloques("fields").Select(Campo).OfType<CampoDelFormulario>().ToList();
        return titulo is null || campos.Count == 0
            ? null
            : new PasoDelFormulario(titulo, campos, paso.TextoPlano("stepDescription"));
    }

    private static CampoDelFormulario? Campo(LectorDelEditor campo)
    {
        var nombre = campo.Texto("fieldName");
        var etiqueta = campo.Texto("fieldLabel");
        if (nombre is null || etiqueta is null)
        {
            return null;
        }

        return new CampoDelFormulario(
            Name: nombre,
            Label: etiqueta,
            Type: campo.Texto("fieldType")?.ToLowerInvariant() ?? "text",
            Required: campo.Interruptor("fieldRequired"),
            Placeholder: campo.Texto("fieldPlaceholder"),
            HelpText: campo.Texto("fieldHelpText"),
            Options: campo.Opciones("fieldOptions"));
    }
}
