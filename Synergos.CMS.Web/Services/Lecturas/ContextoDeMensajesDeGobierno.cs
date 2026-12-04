using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Web.Services.Gobierno;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// La correspondencia del expediente de Gobierno en la bandeja genérica (D-VERT-3.1b): los hilos de contexto
/// <c>gov:{radicado}</c> entre la entidad y el ciudadano, los mismos que la carpeta del ciudadano muestra en el detalle
/// del expediente. El asunto es el radicado.
/// </summary>
/// <remarks>
/// Con la regla de la carpeta, <see cref="CorrespondenciaDelExpediente"/>: un hilo del expediente es uno con la
/// entidad, y sólo la entidad sale como «Entidad». La dirección con que la mensajería la guarda no se publica.
/// </remarks>
public sealed class ContextoDeMensajesDeGobierno : ContextoDeMensajesPorPrefijo
{
    /// <summary>El asunto de un hilo de Gobierno sin radicado.</summary>
    public const string AsuntoSinRadicado = "Correspondencia con la entidad";

    /// <summary>Los hilos de contexto <c>gov</c>.</summary>
    public ContextoDeMensajesDeGobierno()
        : base(CatalogoDeGobierno.Vertical, GovCorrespondenceSeeder.Context)
    {
    }

    /// <inheritdoc />
    public override bool EsDelVertical(string contexto, string contraparte)
        => EsDelVertical(contexto) && CorrespondenciaDelExpediente.EsLaEntidad(contraparte);

    /// <inheritdoc />
    public override Task<string> AsuntoAsync(string contexto, CancellationToken cancellationToken = default)
    {
        var separador = contexto.IndexOf(':', StringComparison.Ordinal);
        var radicado = separador < 0 ? string.Empty : contexto[(separador + 1)..].Trim();
        return Task.FromResult(radicado.Length == 0 ? AsuntoSinRadicado : $"Radicado {radicado}");
    }

    /// <inheritdoc />
    public override Task<string> ParticipanteAsync(string participante, CancellationToken cancellationToken = default)
        => Task.FromResult(CorrespondenciaDelExpediente.EsLaEntidad(participante) ? CorrespondenciaDelExpediente.Entidad : participante);
}
