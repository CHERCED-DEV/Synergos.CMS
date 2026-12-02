using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services.Academy;
using Synergos.CMS.Web.Services.Lecturas;
using static Synergos.CMS.Tests.Controllers.Lecturas.LecturasDePrueba;

namespace Synergos.CMS.Tests.Controllers.Lecturas;

/// <summary>
/// Las matrículas en las lecturas genéricas de pedidos (D-VERT-3.1b), con DOS personas: cada una ve sus matrículas
/// activas y sólo las suyas; la de A, pedida por B, es ajena; y sin sesión no se lee.
/// </summary>
public sealed class LecturaDePedidosDeEducacionContractTests
{
    private const string CorreoDeA = "ana@ejemplo.co";
    private const string CorreoDeB = "beto@ejemplo.co";

    private static async Task<(LecturaDePedidosController Controlador, StubEnrollmentService Matriculas)> ControladorAsync(
        IMemberAccessGate sesion,
        StubEnrollmentService? matriculas = null)
    {
        var cursos = Substitute.For<ICourseCatalogProvider>();
        cursos.GetCourseAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => Curso(ci.ArgAt<string>(0)));
        if (matriculas is null)
        {
            matriculas = new StubEnrollmentService(cursos, Substitute.For<IPaymentProvider>());
            await matriculas.EnrollAsync("c-arquitectura", new Student("Ana", CorreoDeA));
            await matriculas.EnrollAsync("c-ingles", new Student("Beto", CorreoDeB));
        }

        var lectura = new LecturaDePedidosDeEducacion(new MatriculasDelEstudiante(matriculas), cursos, matriculas, Precios());
        var controlador = new LecturaDePedidosController(new ILecturaDePedidos[] { lectura }, sesion)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        return (controlador, matriculas);
    }

    [Fact]
    public async Task Cada_persona_ve_solo_sus_matriculas()
    {
        var (deA, matriculas) = await ControladorAsync(SesionDe(MiClave, CorreoDeA));
        var (deB, _) = await ControladorAsync(SesionDe(OtraClave, CorreoDeB), matriculas);

        var pedidosDeA = Wire(await deA.DelMiembro("educacion", default)).GetProperty("pedidos");
        var pedidosDeB = Wire(await deB.DelMiembro("educacion", default)).GetProperty("pedidos");

        Assert.Equal(new[] { "c-arquitectura" },
            pedidosDeA.EnumerateArray().Select(p => p.GetProperty("lineas")[0].GetProperty("elementoId").GetString()));
        Assert.Equal(new[] { "c-ingles" },
            pedidosDeB.EnumerateArray().Select(p => p.GetProperty("lineas")[0].GetProperty("elementoId").GetString()));
        Assert.Equal(0m, pedidosDeA[0].GetProperty("total").GetProperty("monto").GetDecimal());
    }

    /// <summary>La matrícula de A, pedida por B, es ajena (403); sin sesión también; una que no existe, 404.</summary>
    [Fact]
    public async Task La_matricula_de_otra_persona_es_ajena()
    {
        var (deA, matriculas) = await ControladorAsync(SesionDe(MiClave, CorreoDeA));
        var deAna = (await matriculas.MatriculasActivasDeAsync(CorreoDeA))[0].EnrollmentId;
        var (deB, _) = await ControladorAsync(SesionDe(OtraClave, CorreoDeB), matriculas);
        var (sinSesion, _) = await ControladorAsync(SinSesion(), matriculas);

        Assert.Equal(403, Estado(await deB.Seguimiento("educacion", deAna, default)));
        Assert.Equal(403, Estado(await sinSesion.Seguimiento("educacion", deAna, default)));
        Assert.Equal(404, Estado(await deB.Seguimiento("educacion", "no-existe", default)));

        var propio = Wire(await deA.Seguimiento("educacion", deAna, default));
        Assert.Equal("matriculado", propio.GetProperty("etapaActual").GetString());
    }

    private static IMemberAccessGate SesionDe(Guid clave, string correo)
    {
        var sesion = Substitute.For<IMemberAccessGate>();
        sesion.IsAuthenticated.Returns(true);
        sesion.CurrentMemberKey.Returns(clave);
        sesion.CurrentMemberEmail.Returns(correo);
        sesion.HasAnyRole(Arg.Any<string?>()).Returns(false);
        return sesion;
    }

    private static CourseDetail Curso(string id) => new(
        Course: new CourseSummary(
            Id: id, Title: "Curso " + id, Summary: "Un curso", Category: "Tecnología", Level: "Principiante",
            InstructorName: "Tobías Galindo", CoverImageUrl: null, Price: 0m, Currency: "COP", IsFree: true, Rating: 0,
            LessonCount: 2, DurationMinutes: 60),
        Description: "Un curso",
        Outcomes: [],
        Instructor: new CourseInstructor("ins", "Tobías Galindo", "Arquitecto", "Bio", null),
        Modules: [],
        Plans: []);
}
