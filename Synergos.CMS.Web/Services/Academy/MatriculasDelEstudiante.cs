using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Web.Services.Academy;

/// <summary>
/// Las matrículas de quien estudia: lo «mío» de Educación (D-VERT-3.1b). Lo usan «Mis cursos» (<c>AcademyController</c>)
/// y la lectura genérica de pedidos; cuáles son activas y de quién lo decide
/// <see cref="StubEnrollmentService.MatriculasActivasDeAsync"/>.
/// </summary>
/// <remarks>
/// Quien estudia es el correo de la sesión. Antes de leer se anotan las matrículas de la puerta que se cerraron y el libro
/// no tiene, por la clave del miembro (con techo), como siempre en «Mis cursos».
/// </remarks>
public sealed class MatriculasDelEstudiante
{
    private readonly StubEnrollmentService _matriculas;
    private readonly RegistroDeMatriculasDeLaPuerta? _registro;

    /// <summary>Sobre el servicio de matrículas y, si el sitio matricula por la puerta, su registro.</summary>
    public MatriculasDelEstudiante(StubEnrollmentService matriculas, RegistroDeMatriculasDeLaPuerta? registro = null)
    {
        _matriculas = matriculas ?? throw new ArgumentNullException(nameof(matriculas));
        _registro = registro;
    }

    /// <summary>El correo de quien estudia, o nulo sin sesión o sin correo.</summary>
    public static string? Estudiante(IMemberAccessGate sesion)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        return sesion.IsAuthenticated && !string.IsNullOrWhiteSpace(sesion.CurrentMemberEmail)
            ? sesion.CurrentMemberEmail
            : null;
    }

    /// <summary>Anota las matrículas de la puerta del miembro de la sesión; sin puerta o sin clave, nada.</summary>
    public static Task ReconciliarAsync(
        RegistroDeMatriculasDeLaPuerta? registro,
        IMemberAccessGate sesion,
        string estudiante,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        return registro is not null && sesion.CurrentMemberKey is { } miembro
            ? registro.ReconciliarAsync(miembro, sesion.CurrentMemberDisplayName, estudiante, cancellationToken)
            : Task.CompletedTask;
    }

    /// <summary>Las matrículas activas de la sesión, reconciliadas.</summary>
    public async Task<IReadOnlyList<MatriculaActiva>> ActivasAsync(IMemberAccessGate sesion, CancellationToken cancellationToken)
    {
        if (Estudiante(sesion) is not { } estudiante)
        {
            return [];
        }

        await ReconciliarAsync(_registro, sesion, estudiante, cancellationToken).ConfigureAwait(false);
        return await _matriculas.MatriculasActivasDeAsync(estudiante, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Una matrícula para la sesión: no existe (o no está activa), es ajena, o leída.</summary>
    public async Task<(ResultadoDeLaLectura Resultado, MatriculaActiva? Matricula)> MatriculaAsync(
        string id,
        IMemberAccessGate sesion,
        CancellationToken cancellationToken)
    {
        var estudiante = Estudiante(sesion);
        if (estudiante is not null)
        {
            await ReconciliarAsync(_registro, sesion, estudiante, cancellationToken).ConfigureAwait(false);
        }

        var matricula = await _matriculas.MatriculaActivaAsync(id, cancellationToken).ConfigureAwait(false);
        if (matricula is null)
        {
            return (ResultadoDeLaLectura.NoExiste, null);
        }

        return string.Equals(matricula.Estudiante, estudiante, StringComparison.OrdinalIgnoreCase)
            ? (ResultadoDeLaLectura.Leida, matricula)
            : (ResultadoDeLaLectura.Ajena, null);
    }
}
