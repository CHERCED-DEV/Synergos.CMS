using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Services.Academy;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Las opiniones de un curso en la lectura genérica (D-VERT-3.1b, decisión A): las mismas que la ficha del curso de la
/// academia, con la regla de <see cref="ResenasDeCursos"/>. <c>verificada</c>: la escribió alguien con una matrícula activa
/// en el curso; <c>puedeResenar</c>: quien lee la tiene.
/// </summary>
/// <remarks>
/// Quien puede opinar se reconoce por la matrícula de su correo, como en «Mis cursos», así que la lectura recibe la
/// sesión entera y no sólo la clave. Sin sesión nadie puede opinar.
/// </remarks>
public sealed class LecturaDeResenasDeEducacion : ILecturaDeResenas
{
    private readonly ICourseCatalogProvider _cursos;
    private readonly ResenasDeCursos _resenas;

    /// <summary>Sobre el catálogo de la academia y sus opiniones.</summary>
    public LecturaDeResenasDeEducacion(ICourseCatalogProvider cursos, ResenasDeCursos resenas)
    {
        _cursos = cursos ?? throw new ArgumentNullException(nameof(cursos));
        _resenas = resenas ?? throw new ArgumentNullException(nameof(resenas));
    }

    /// <inheritdoc />
    public string Vertical => CatalogoDeEducacion.Vertical;

    /// <inheritdoc />
    /// <remarks>Con la clave sola no se sabe la matrícula: no puede opinar.</remarks>
    public Task<ResenasDelElemento?> DelElementoAsync(string id, Guid? miembro, CancellationToken cancellationToken = default)
        => LeerAsync(id, null, cancellationToken);

    /// <inheritdoc />
    public Task<ResenasDelElemento?> DelElementoAsync(string id, IMemberAccessGate sesion, CancellationToken cancellationToken = default)
        => LeerAsync(id, sesion, cancellationToken);

    private async Task<ResenasDelElemento?> LeerAsync(string id, IMemberAccessGate? sesion, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id)
            || await _cursos.GetCourseAsync(id.Trim(), cancellationToken).ConfigureAwait(false) is not { } curso)
        {
            return null;
        }

        var cursoId = curso.Course.Id;
        var opiniones = await _resenas.DelCursoAsync(cursoId, cancellationToken).ConfigureAwait(false);
        return new ResenasDelElemento(
            Id: cursoId,
            Resumen: ResenasDeCursos.CalificacionDe(opiniones),
            Resenas: opiniones
                .Select(r => new ResenaDelElemento(r.Autor, r.Calificacion, r.Titulo, r.Texto, r.Fecha, r.Verificada))
                .ToList(),
            PuedeResenar: sesion is not null
                && await _resenas.PuedeResenarAsync(sesion, cursoId, cancellationToken).ConfigureAwait(false));
    }
}
