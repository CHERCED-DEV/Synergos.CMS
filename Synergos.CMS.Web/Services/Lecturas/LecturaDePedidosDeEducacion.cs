using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Services.Academy;

namespace Synergos.CMS.Web.Services.Lecturas;

/// <summary>
/// Las matrículas como pedidos genéricos (D-VERT-3.1b): <c>api/lecturas/educacion/pedidos</c>. Lee por
/// <see cref="MatriculasDelEstudiante"/>, lo mismo que «Mis cursos»: las activas, con lo que se pagó.
/// </summary>
/// <remarks>
/// <para><b>Educación reconoce por el correo</b>, así que sobrescribe la lectura con la sesión.</para>
///
/// <para>El total es el de la matrícula (cero en un curso gratuito), no el precio de hoy del curso. Un curso que se
/// despublicó se omite, como en «Mis cursos». El seguimiento es el avance: matriculado, en curso y terminado.</para>
/// </remarks>
public sealed class LecturaDePedidosDeEducacion : ILecturaDePedidos
{
    /// <summary>Por qué una matrícula no se devuelve desde aquí.</summary>
    public const string SinDevolucion = "educacion.sin_devolucion";

    private readonly MatriculasDelEstudiante _matriculas;
    private readonly ICourseCatalogProvider _cursos;
    private readonly IEnrollmentService _avance;
    private readonly IPriceFormatter _precios;

    /// <summary>Sobre las matrículas del estudiante, el catálogo de cursos y su avance.</summary>
    public LecturaDePedidosDeEducacion(
        MatriculasDelEstudiante matriculas,
        ICourseCatalogProvider cursos,
        IEnrollmentService avance,
        IPriceFormatter precios)
    {
        _matriculas = matriculas ?? throw new ArgumentNullException(nameof(matriculas));
        _cursos = cursos ?? throw new ArgumentNullException(nameof(cursos));
        _avance = avance ?? throw new ArgumentNullException(nameof(avance));
        _precios = precios ?? throw new ArgumentNullException(nameof(precios));
    }

    /// <inheritdoc />
    public string Vertical => CatalogoDeEducacion.Vertical;

    /// <inheritdoc />
    /// <remarks>Con la clave sola no se sabe de qué correo son las matrículas: ninguna.</remarks>
    public Task<IReadOnlyList<PedidoDelMiembro>> DelMiembroAsync(Guid miembro, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<PedidoDelMiembro>>([]);

    /// <inheritdoc />
    public async Task<IReadOnlyList<PedidoDelMiembro>> DelMiembroAsync(IMemberAccessGate sesion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        var activas = await _matriculas.ActivasAsync(sesion, cancellationToken).ConfigureAwait(false);
        var pedidos = new List<PedidoDelMiembro>(activas.Count);
        foreach (var matricula in activas)
        {
            if (await _cursos.GetCourseAsync(matricula.CourseId, cancellationToken).ConfigureAwait(false) is not { } curso)
            {
                continue;
            }

            var total = new Precio(matricula.Total, matricula.Currency, _precios.Format(matricula.Total, matricula.Currency));
            pedidos.Add(new PedidoDelMiembro(
                Referencia: matricula.EnrollmentId,
                Numero: matricula.OrderRef ?? matricula.EnrollmentId,
                Estado: "activa",
                Fecha: matricula.CreatedAt,
                Total: total,
                Lineas:
                [
                    new LineaDelPedido(
                        Id: matricula.EnrollmentId,
                        ElementoId: matricula.CourseId,
                        OpcionId: null,
                        Titulo: curso.Course.Title,
                        Cantidad: 1,
                        Unitario: total,
                        Total: total,
                        PuedeDevolverse: false,
                        MotivoSinDevolucion: SinDevolucion),
                ]));
        }

        return pedidos;
    }

    /// <inheritdoc />
    public async Task<LecturaPorReferencia<SeguimientoDelPedido>> SeguimientoAsync(
        string referencia,
        IMemberAccessGate sesion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sesion);
        if (string.IsNullOrWhiteSpace(referencia))
        {
            return LecturaPorReferencia.NoExiste<SeguimientoDelPedido>();
        }

        var (resultado, matricula) = await _matriculas.MatriculaAsync(referencia.Trim(), sesion, cancellationToken).ConfigureAwait(false);
        if (resultado == ResultadoDeLaLectura.NoExiste)
        {
            return LecturaPorReferencia.NoExiste<SeguimientoDelPedido>();
        }

        if (resultado == ResultadoDeLaLectura.Ajena || matricula is null)
        {
            return LecturaPorReferencia.Ajena<SeguimientoDelPedido>();
        }

        var avance = await _avance.GetProgressAsync(matricula.CourseId, matricula.Estudiante, cancellationToken).ConfigureAwait(false);
        var terminado = avance.Percent >= 100;
        var empezado = avance.CompletedLessonIds.Count > 0;
        var actual = terminado ? "terminado" : empezado ? "en_curso" : "matriculado";
        var etapas = new List<EtapaDelSeguimiento>
        {
            new("matriculado", "Matriculado", actual == "matriculado" ? "actual" : "hecha", matricula.CreatedAt, null),
            new("en_curso", "En curso", actual == "en_curso" ? "actual" : terminado ? "hecha" : "pendiente", null, $"{avance.Percent} %"),
            new("terminado", "Terminado", terminado ? "actual" : "pendiente", null, null),
        };
        return LecturaPorReferencia.Leida(new SeguimientoDelPedido(
            Referencia: matricula.EnrollmentId,
            Numero: matricula.OrderRef ?? matricula.EnrollmentId,
            Estado: actual,
            EtapaActual: actual,
            Etapas: etapas));
    }
}
