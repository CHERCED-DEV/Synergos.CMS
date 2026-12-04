using System.Text.Json;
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

namespace Synergos.CMS.Tests.Controllers;

/// <summary>
/// Las opiniones de los cursos (decisión A de 001), con DOS personas: Ana, matriculada en el curso, y Beto, matriculado
/// en OTRO curso. Opina sólo quien tiene una matrícula activa en el curso, una por estudiante y curso, sale con su nombre
/// visible y nunca con el correo, y la calificación del curso es el promedio de las verificadas: sin ninguna, ausente.
/// La academia y la lectura genérica dicen lo mismo.
/// </summary>
public sealed class ResenasDeCursosDeDosPersonasTests
{
    private const string Curso = "c-redes";
    private const string OtroCurso = "c-ingles";
    private const string CorreoDeA = "ana@ejemplo.co";
    private const string CorreoDeB = "beto@ejemplo.co";

    private static readonly Guid ClaveDeA = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid ClaveDeB = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");

    private static readonly JsonSerializerOptions ComoAspNet = new(JsonSerializerDefaults.Web);

    private sealed record Escenario(ICourseCatalogProvider Cursos, StubEnrollmentService Matriculas, ResenasDeCursos Resenas);

    private static async Task<Escenario> EscenarioAsync()
    {
        var cursos = Substitute.For<ICourseCatalogProvider>();
        cursos.GetCourseAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.ArgAt<string>(0) is Curso or OtroCurso ? Detalle(ci.ArgAt<string>(0)) : null);
        cursos.SearchAsync(Arg.Any<CourseQuery>(), Arg.Any<CancellationToken>())
            .Returns(new CourseSearchResult([Resumen(Curso), Resumen(OtroCurso)], 2));

        var matriculas = new StubEnrollmentService(cursos, Substitute.For<IPaymentProvider>());
        await matriculas.EnrollAsync(Curso, new Student("Ana", CorreoDeA));
        await matriculas.EnrollAsync(OtroCurso, new Student("Beto", CorreoDeB));
        return new Escenario(
            cursos,
            matriculas,
            new ResenasDeCursos(new InMemoryJsonEntityStore(), new MatriculasDelEstudiante(matriculas)));
    }

    private static AcademyController Academia(Escenario e, IMemberAccessGate sesion) =>
        new(e.Cursos, e.Matriculas, Substitute.For<ICertificateService>(), Precios(), sesion, e.Matriculas, resenas: e.Resenas)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

    private static LecturaDeResenasController Lectura(Escenario e, IMemberAccessGate sesion) =>
        new(new ILecturaDeResenas[] { new LecturaDeResenasDeEducacion(e.Cursos, e.Resenas) }, sesion)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

    private static IMemberAccessGate SesionDe(Guid clave, string correo, string? nombre)
    {
        var sesion = Substitute.For<IMemberAccessGate>();
        sesion.IsAuthenticated.Returns(true);
        sesion.CurrentMemberKey.Returns(clave);
        sesion.CurrentMemberEmail.Returns(correo);
        sesion.CurrentMemberDisplayName.Returns(nombre);
        sesion.HasAnyRole(Arg.Any<string?>()).Returns(false);
        return sesion;
    }

    private static IMemberAccessGate Ana(string? nombre = "Ana Restrepo") => SesionDe(ClaveDeA, CorreoDeA, nombre);

    private static IMemberAccessGate Beto() => SesionDe(ClaveDeB, CorreoDeB, "Beto Gómez");

    private static AcademyController.CourseReviewRequest Opinion(
        int nota,
        string texto,
        Dictionary<string, int>? criterios = null,
        string titulo = "Mi opinión") => new(nota, titulo, texto, criterios);

    private static JsonElement Cuerpo(IActionResult resultado)
    {
        var objeto = Assert.IsAssignableFrom<ObjectResult>(resultado);
        return JsonDocument.Parse(JsonSerializer.Serialize(objeto.Value, objeto.Value!.GetType(), ComoAspNet)).RootElement.Clone();
    }

    private static string Error(IActionResult resultado) => Cuerpo(resultado).GetProperty("error").GetString()!;

    private static async Task<JsonElement> FichaAsync(Escenario e, IMemberAccessGate sesion)
        => Wire(await Academia(e, sesion).Course(Curso, default));

    private static async Task<JsonElement> LecturaAsync(Escenario e, IMemberAccessGate sesion)
        => Wire(await Lectura(e, sesion).DelElemento("educacion", Curso, default));

    [Fact]
    public async Task Quien_no_esta_matriculado_en_el_curso_no_opina_y_lee_por_que()
    {
        var e = await EscenarioAsync();

        var deBeto = await Academia(e, Beto()).SubmitCourseReview(Curso, Opinion(5, "Excelente"), default);

        Assert.Equal(403, Estado(deBeto));
        Assert.Equal(ResenasDeCursos.SinMatricula, Error(deBeto));
        Assert.Empty((await e.Resenas.DelCursoAsync(Curso)));

        Assert.True((await FichaAsync(e, Ana())).GetProperty("canReview").GetBoolean());
        Assert.False((await FichaAsync(e, Beto())).GetProperty("canReview").GetBoolean());
        Assert.False((await FichaAsync(e, SinSesion())).GetProperty("canReview").GetBoolean());

        Assert.True((await LecturaAsync(e, Ana())).GetProperty("puedeResenar").GetBoolean());
        Assert.False((await LecturaAsync(e, Beto())).GetProperty("puedeResenar").GetBoolean());
        Assert.False((await LecturaAsync(e, SinSesion())).GetProperty("puedeResenar").GetBoolean());
    }

    [Fact]
    public async Task Una_opinion_por_estudiante_y_curso_la_segunda_edita_la_primera()
    {
        var e = await EscenarioAsync();

        var primera = await Academia(e, Ana()).SubmitCourseReview(Curso, Opinion(5, "Muy claro"), default);
        var segunda = await Academia(e, Ana()).SubmitCourseReview(Curso, Opinion(3, "Lo pensé mejor"), default);

        Assert.Equal(201, Estado(primera));
        Assert.Equal(200, Estado(segunda));

        var ficha = await FichaAsync(e, Beto());
        var opinion = Assert.Single(ficha.GetProperty("reviews").EnumerateArray());
        Assert.Equal("Lo pensé mejor", opinion.GetProperty("body").GetString());
        Assert.Equal(3, opinion.GetProperty("rating").GetInt32());
        Assert.Equal(1, ficha.GetProperty("reviewSummary").GetProperty("count").GetInt32());
        Assert.Equal(3d, ficha.GetProperty("course").GetProperty("rating").GetDouble());

        var lectura = await LecturaAsync(e, Beto());
        Assert.Single(lectura.GetProperty("resenas").EnumerateArray());
        Assert.Equal(1, lectura.GetProperty("resumen").GetProperty("cantidad").GetInt32());
    }

    [Fact]
    public async Task Sin_opiniones_la_calificacion_del_curso_esta_ausente_y_no_es_la_del_catalogo()
    {
        var e = await EscenarioAsync();

        var antes = await FichaAsync(e, SinSesion());
        Assert.Equal(JsonValueKind.Null, antes.GetProperty("course").GetProperty("rating").ValueKind);
        Assert.Equal(JsonValueKind.Null, antes.GetProperty("reviewSummary").ValueKind);
        Assert.Empty(antes.GetProperty("reviews").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, (await LecturaAsync(e, SinSesion())).GetProperty("resumen").ValueKind);
        Assert.All(
            Wire(await Academia(e, SinSesion()).Courses(null, null, null, null, null, default)).GetProperty("courses").EnumerateArray(),
            c => Assert.Equal(JsonValueKind.Null, c.GetProperty("rating").ValueKind));

        await Academia(e, Ana()).SubmitCourseReview(Curso, Opinion(4, "Bien explicado", new() { ["claridad"] = 5 }), default);

        var despues = Wire(await Academia(e, SinSesion()).Courses(null, null, null, null, "rating", default)).GetProperty("courses");
        Assert.Equal(Curso, despues[0].GetProperty("id").GetString());
        Assert.Equal(4d, despues[0].GetProperty("rating").GetDouble());
        Assert.Equal(JsonValueKind.Null, despues[1].GetProperty("rating").ValueKind);

        var resumen = (await FichaAsync(e, SinSesion())).GetProperty("reviewSummary");
        Assert.Equal(4d, resumen.GetProperty("average").GetDouble());
        Assert.Equal(1, resumen.GetProperty("distribution").EnumerateArray().Single(b => b.GetProperty("stars").GetInt32() == 4).GetProperty("count").GetInt32());
        var criterios = resumen.GetProperty("criteria").EnumerateArray().ToDictionary(c => c.GetProperty("id").GetString()!);
        Assert.Equal(["claridad", "utilidad", "ritmo"], criterios.Keys);
        Assert.Equal(5d, criterios["claridad"].GetProperty("score").GetDouble());
        Assert.Equal(JsonValueKind.Null, criterios["utilidad"].GetProperty("score").ValueKind);
        Assert.Equal(JsonValueKind.Null, criterios["ritmo"].GetProperty("score").ValueKind);
    }

    [Fact]
    public async Task Los_tres_criterios_se_preguntan_aunque_nadie_haya_opinado()
    {
        var e = await EscenarioAsync();

        var ficha = await FichaAsync(e, Ana());

        Assert.Equal(JsonValueKind.Null, ficha.GetProperty("reviewSummary").ValueKind);
        Assert.Equal(
            [("claridad", "Claridad"), ("utilidad", "Utilidad"), ("ritmo", "Ritmo")],
            ficha.GetProperty("reviewCriteria").EnumerateArray()
                .Select(c => (c.GetProperty("id").GetString(), c.GetProperty("label").GetString())));
    }

    [Fact]
    public async Task La_consola_ordena_como_mejor_valorados_y_los_cursos_sin_opiniones_van_al_final()
    {
        const string SinOpiniones = "c-arte";
        var e = await EscenarioAsync();
        e.Cursos.SearchAsync(Arg.Any<CourseQuery>(), Arg.Any<CancellationToken>()).Returns(new CourseSearchResult(
            [Resumen(SinOpiniones) with { Rating = 4.9 }, Resumen(Curso), Resumen(OtroCurso)], 3));
        e.Cursos.GetForInstructorAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new InstructorCoursesResult("admin@ejemplo.co", [], 0, 0m, "COP"));
        await Academia(e, Ana()).SubmitCourseReview(Curso, Opinion(3, "Regular"), default);
        await Academia(e, Beto()).SubmitCourseReview(OtroCurso, Opinion(5, "Excelente"), default);

        var admin = Substitute.For<IMemberAccessGate>();
        admin.IsAuthenticated.Returns(true);
        admin.CurrentMemberEmail.Returns("admin@ejemplo.co");
        admin.HasAnyRole(Arg.Any<string?>()).Returns(true);
        var consola = Wire(await Academia(e, admin).InstructorCourses(default)).GetProperty("courses");
        var mejorValorados = Wire(await Academia(e, SinSesion()).Courses(null, null, null, null, "rating", default)).GetProperty("courses");

        string[] esperado = [OtroCurso, Curso, SinOpiniones];
        Assert.Equal(esperado, consola.EnumerateArray().Select(c => c.GetProperty("id").GetString()));
        Assert.Equal(esperado, mejorValorados.EnumerateArray().Select(c => c.GetProperty("id").GetString()));
        Assert.Equal(JsonValueKind.Null, consola[2].GetProperty("rating").ValueKind);
    }

    [Fact]
    public async Task Quien_opina_sale_con_su_nombre_visible_y_nunca_con_el_correo()
    {
        var e = await EscenarioAsync();
        await Academia(e, Ana()).SubmitCourseReview(Curso, Opinion(5, "Muy claro"), default);

        var ficha = await FichaAsync(e, Beto());
        var lectura = await LecturaAsync(e, Beto());
        Assert.Equal("Ana Restrepo", ficha.GetProperty("reviews")[0].GetProperty("author").GetString());
        Assert.True(ficha.GetProperty("reviews")[0].GetProperty("verified").GetBoolean());
        Assert.Equal("Ana Restrepo", lectura.GetProperty("resenas")[0].GetProperty("autor").GetString());
        Assert.True(lectura.GetProperty("resenas")[0].GetProperty("verificada").GetBoolean());

        await Academia(e, Ana(nombre: CorreoDeA)).SubmitCourseReview(Curso, Opinion(4, "Lo edité"), default);

        ficha = await FichaAsync(e, Beto());
        lectura = await LecturaAsync(e, Beto());
        Assert.Equal(ResenasDeCursos.AutorSinNombre, ficha.GetProperty("reviews")[0].GetProperty("author").GetString());
        Assert.DoesNotContain(CorreoDeA, ficha.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(CorreoDeA, lectura.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ClaveDeA.ToString(), ficha.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Sin_sesion_401_un_borrador_invalido_400_con_su_motivo_y_un_curso_que_no_existe_404()
    {
        var e = await EscenarioAsync();

        Assert.Equal(401, Estado(await Academia(e, SinSesion()).SubmitCourseReview(Curso, Opinion(5, "Excelente"), default)));
        Assert.Equal(404, Estado(await Academia(e, Ana()).SubmitCourseReview("no-existe", Opinion(5, "Excelente"), default)));

        var sinNota = await Academia(e, Ana()).SubmitCourseReview(Curso, Opinion(6, "Excelente"), default);
        var largo = await Academia(e, Ana()).SubmitCourseReview(Curso, Opinion(5, new string('a', ResenasDeCursos.MaximoDelTexto + 1)), default);
        var sinTexto = await Academia(e, Ana()).SubmitCourseReview(Curso, Opinion(5, "   "), default);
        var criterioAjeno = await Academia(e, Ana()).SubmitCourseReview(Curso, Opinion(5, "Excelente", new() { ["limpieza"] = 5 }), default);
        var tituloLargo = await Academia(e, Ana()).SubmitCourseReview(
            Curso, Opinion(5, "Excelente", titulo: new string('t', ResenasDeCursos.MaximoDelTitulo + 1)), default);

        Assert.All(new[] { sinNota, largo, sinTexto, criterioAjeno, tituloLargo }, r => Assert.Equal(400, Estado(r)));
        Assert.Equal("La calificación va de 1 a 5.", Error(sinNota));
        Assert.Equal($"El texto admite hasta {ResenasDeCursos.MaximoDelTexto} caracteres.", Error(largo));
        Assert.Empty(await e.Resenas.DelCursoAsync(Curso));
    }

    private static CourseSummary Resumen(string id) => new(
        Id: id, Title: "Curso " + id, Summary: "Un curso", Category: "Tecnología", Level: "Principiante",
        InstructorName: "Tobías Galindo", CoverImageUrl: null, Price: 0m, Currency: "COP", IsFree: true, Rating: 4.8,
        LessonCount: 2, DurationMinutes: 60);

    private static CourseDetail Detalle(string id) => new(
        Course: Resumen(id),
        Description: "Un curso",
        Outcomes: [],
        Instructor: new CourseInstructor("ins", "Tobías Galindo", "Arquitecto", "Bio", null),
        Modules: [],
        Plans: []);
}
