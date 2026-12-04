using Microsoft.Extensions.Options;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Notifications;
using Synergos.CMS.Web.Services;
using Synergos.CMS.Web.Services.Academy;
using Synergos.CMS.Web.Services.Catalog;
using Umbraco.Cms.Core.Notifications;

namespace Synergos.CMS.Web.Composers;

public sealed partial class SeamComposer
{
    private static void ComposeAcademy(IUmbracoBuilder builder)
    {
        var services = builder.Services;

        // La configuración de negocio de la academia (ADR 0137, escala #196): dónde vive su API,
        // por sitio. La lee el resolver del elemento.
        services.AddSeccionDeNegocio<AcademyFeatureSettings, NegocioDeAcademy>(
            builder.Config.GetSection("Synergos:Features:Academy"));

        // OLA 4 Educación — LMS (doc educacion-app-spec). Dos seams stub-first,
        // aditivos (no tocan Booking/Travel/Shop/Blogs). ADR 0002 (Application pura,
        // sin Umbraco) + ADR 0075 (seam con tests canónicos).
        //   - ICourseCatalogProvider: catálogo buscable (texto/categoría/nivel →
        //     cursos) + detalle del curso (PDP: módulos → lecciones + instructor +
        //     planes de precio/cuotas). Stub: catálogo sembrado (3 categorías ×
        //     cursos × módulos × lecciones). Adapter real: Examine sobre coursePage.
        //     POLIMORFISMO Blogs: el contenido editorial de cada lección NO se
        //     duplica — se SIEMBRA en el IContentStream EXISTENTE con Kind=lesson y
        //     se referencia por id (DIP; depende de la abstracción de feed, no del
        //     módulo Blogs ni de su schema; no instancia Blogs). Por eso el catálogo
        //     recibe el IContentStream ya registrado arriba.
        //   - IEnrollmentService: motor transaccional de matrícula + progreso,
        //     calcando StubShopOrderService/StubReservationService. Resuelve el
        //     precio real desde el catálogo (anti-tampering), abre UNA sesión de
        //     pago (IPaymentProvider) si el curso es de pago o activa la matrícula
        //     de inmediato si es gratis; Confirm captura y activa. Añade lo propio
        //     del LMS: progreso por lección (idempotente) + certificado al 100%.
        // OLA 5 Educación (doc 21 §2.4) — app completa: certificado verificable
        // público (seam DEDICADO ICertificateService), panel del instructor
        // (GetForInstructorAsync con métricas + PublishCourseAsync al catálogo) y
        // tracking del ciclo de aprendizaje (enrolled→in-progress→completed). El
        // motor de matrícula ahora ALIMENTA su timeline de aprendizaje (instancia
        // PROPIA del seam genérico IOrderTrackingService con AcademyPipeline — NO
        // reusa el singleton de Tienda, cuyo pipeline es de envío) y expone la cara
        // de lectura IEnrollmentMetrics (alumnos/ingresos por curso) que el catálogo
        // COMPONE para el panel (DIP, sin duplicar el estado de matrículas). El
        // catálogo recibe ese seam por property injection DESPUÉS de construir ambos
        // singletons, para no crear un ciclo catálogo↔matrícula en el ctor.
        //
        // Singletons — el estado (matrículas + progreso + lecciones sembradas +
        // cursos publicados + timelines) vive en el proceso, igual que el resto de
        // stubs del motor.
        // De dónde salen los cursos: el seed de demo o el CONTENIDO que autoró el editor
        // (coursePage + su currículum). Calco del registro de Eventos y de Tienda — mismo flag,
        // mismo rollback de una línea sin redeploy (`Synergos:Catalog:Sources:Academy = demo`).
        //
        // Singleton por lo mismo que la fuente de Eventos: UmbracoCourseCatalogSource sólo
        // sostiene IUmbracoContextAccessor (un ACCESSOR, que resuelve el contexto por llamada),
        // IOptionsMonitor e ILogger. Ninguno es Scoped, así que no hay dependencia cautiva.
        services.AddSingleton<UmbracoCourseCatalogSource>(sp =>
            ActivatorUtilities.CreateInstance<UmbracoCourseCatalogSource>(sp));
        services.AddSingleton<ICatalogSource<AuthoredCourse>>(sp =>
            sp.GetRequiredService<UmbracoCourseCatalogSource>());

        // Las DOS implementaciones se registran por su tipo concreto, y `ICourseCatalogProvider`
        // apunta a la que el flag elija. Es lo que permite que la property injection de
        // EnrollmentMetrics (abajo) aterrice en la instancia que de verdad sirve el catálogo.
        // El día con que se fecha una publicación es el del sitio (Synergos:Listados). El stub anota en el store las
        // lecciones de la demo que ya sembró: un arranque no las vuelve a sembrar (012-blogs-social, el catálogo lento).
        services.AddSingleton<StubCourseCatalogProvider>(sp =>
            new StubCourseCatalogProvider(
                // El stream por debajo del decorador que nombra a los instructores (D-VERT-1): ver SeamComposer.Social.
                sp.GetRequiredService<StreamSinRetirados>(),
                sp.GetRequiredService<IOptions<ListadosSettings>>().Value.Zona(),
                sp.GetRequiredService<IJsonEntityStore>()));
        services.AddSingleton<CatalogCourseCatalogProvider>(sp =>
            new CatalogCourseCatalogProvider(
                sp.GetRequiredService<ICatalogSource<AuthoredCourse>>(),
                sp.GetRequiredService<IJsonEntityStore>(),
                sp.GetRequiredService<StreamSinRetirados>(),
                sp.GetRequiredService<IOptions<ListadosSettings>>().Value.Zona()));
        services.AddSingleton<ICourseCatalogProvider>(sp =>
            IsCmsSource(sp, UmbracoCourseCatalogSource.Vertical)
                ? sp.GetRequiredService<CatalogCourseCatalogProvider>()
                : (ICourseCatalogProvider)sp.GetRequiredService<StubCourseCatalogProvider>());

        // D-VERT-3.1b, tanda 3 — las matrículas en las lecturas genéricas de pedidos (api/lecturas/educacion/pedidos): por
        // MatriculasDelEstudiante, lo mismo que «Mis cursos» (las activas, reconciliadas con la puerta), con lo que se pagó.
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDePedidos>(sp => new Synergos.CMS.Web.Services.Lecturas.LecturaDePedidosDeEducacion(
            new MatriculasDelEstudiante(sp.GetRequiredService<StubEnrollmentService>(), sp.GetService<RegistroDeMatriculasDeLaPuerta>()),
            sp.GetRequiredService<ICourseCatalogProvider>(),
            sp.GetRequiredService<IEnrollmentService>(),
            sp.GetRequiredService<IPriceFormatter>()));

        // Decisión A de 001 — las opiniones de los cursos, con UNA regla para la academia y para la lectura genérica
        // (api/lecturas/educacion/catalogo/{id}/resenas): opina quien tiene una matrícula activa en el curso, una por
        // estudiante y curso, y la calificación del curso es el promedio de las verificadas.
        services.AddSingleton<ResenasDeCursos>(sp => new ResenasDeCursos(
            sp.GetRequiredService<IJsonEntityStore>(),
            new MatriculasDelEstudiante(sp.GetRequiredService<StubEnrollmentService>(), sp.GetService<RegistroDeMatriculasDeLaPuerta>()),
            sp.GetService<TimeProvider>(),
            sp.GetRequiredService<IOptions<ListadosSettings>>().Value.Zona()));
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDeResenas>(sp => new Synergos.CMS.Web.Services.Lecturas.LecturaDeResenasDeEducacion(
            sp.GetRequiredService<ICourseCatalogProvider>(),
            sp.GetRequiredService<ResenasDeCursos>()));

        // D-VERT-3, tanda 2 — los cursos en las lecturas genéricas (api/lecturas/educacion/…), sobre la MISMA fachada que la
        // academia, y con su misma regla de nivel. Transient, como las demás lecturas.
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDelCatalogo>(sp => CatalogoDeEducacion.Lectura(
            sp.GetRequiredService<ICourseCatalogProvider>(),
            sp.GetRequiredService<IOptionsMonitor<CatalogSettings>>().CurrentValue,
            sp.GetRequiredService<IPriceFormatter>()));
        services.AddSingleton<StubEnrollmentService>(sp =>
        {
            // Durabilidad (doc 25): el estado de matrículas + progreso vive tras el store
            // genérico (resourceTypes "enrollments"/"course-progress") → sobrevive un reinicio.
            var enrollment = new StubEnrollmentService(
                sp.GetRequiredService<ICourseCatalogProvider>(),
                sp.GetRequiredService<IPaymentProvider>(),
                Tracking(sp, StubEnrollmentService.AcademyPipeline, "tracking-academy", "academy"),
                sp.GetRequiredService<IJsonEntityStore>(),
                null,
                notifier: sp.GetRequiredService<ITransactionalNotifier>());
            // Enchufa la cara de lectura en el catálogo (DIP) para el panel del
            // instructor — se resuelve tras construir ambos singletons.
            //
            // Va sobre la instancia REGISTRADA como ICourseCatalogProvider, no sobre el stub
            // por su nombre: con `Sources:Academy = cms` el catálogo es el otro, y enchufarlo
            // al stub dejaría el panel del instructor en 0 alumnos y $0 — en silencio, y con
            // los tests en verde, porque los tests cablean la inyección ellos mismos. Es el
            // modo de fallo que el ctor del stub ya advertía, entrando por otra puerta.
            // Hay gate (AcademyCatalogSourceTests).
            switch (sp.GetRequiredService<ICourseCatalogProvider>())
            {
                case CatalogCourseCatalogProvider cms:
                    cms.EnrollmentMetrics = enrollment;
                    break;
                case StubCourseCatalogProvider stub:
                    stub.EnrollmentMetrics = enrollment;
                    break;
            }
            return enrollment;
        });
        services.AddSingleton<IEnrollmentService>(sp => sp.GetRequiredService<StubEnrollmentService>());
        services.AddSingleton<IEnrollmentMetrics>(sp => sp.GetRequiredService<StubEnrollmentService>());
        // Lo que cierra la puerta (010-educacion-matricula) se anota en el MISMO libro: el aula no distingue el camino.
        services.AddSingleton<IMatriculasDeLaPuerta>(sp => sp.GetRequiredService<StubEnrollmentService>());
        // Certificado verificable — seam dedicado, compone catálogo + motor.
        //
        // ADR 0124: el id lo FIRMA ICertificateIdSigner (HMAC-SHA256 con llave del servidor,
        // persistida cifrada por CertificateSigningKeyProvider, calcando el firmante de los
        // e-tickets). Antes era un FNV-1a de 31 bits SIN secreto sobre "curso|alumno": quien
        // supiera un id de curso —que es público— y adivinara un correo calculaba el id del
        // certificado de esa persona. Con la verificación abierta al público, eso no habría
        // sido una credencial sino un padrón consultable de quién estudió qué.
        //
        // El índice de emitidos pasa además a IJsonEntityStore (familia "certificates") para
        // que un QR impreso en un diploma siga verificando después de un reinicio.
        services.AddSingleton<CertificateSigningKeyProvider>();

        // Quién CUSTODIA esa llave (hallazgo #45). La sección se ENLAZA: sin esto el cliente
        // recibe un AcademySettings recién construido y el propósito del sello se queda en su
        // default en silencio — sellaría bajo una etiqueta que el despliegue no configuró.
        services.Configure<AcademySettings>(builder.Config.GetSection("Synergos:Academy"));

        if (Interruptor.Encendido(builder.Config, "Synergos:Academy:Mode", "Api", new AcademySettings().Mode))
        {
            // La cadena entera la arma la pieza (#178). El firmante ya no re-aplica URL, llave ni
            // techo por su cuenta: había dos fuentes para el mismo dato.
            services.AddClienteDelArbolDeServicios(
                HttpCertificateIdSigner.ClientName,
                DestinoDelArbol.De(builder.Config.GetSection("Synergos:Academy"), "http://127.0.0.1:5218/", 10));

            // El firmante local NO se descarta: se le pasa como VERIFICADOR de los ids
            // anteriores al cableado. El sello y el HMAC local no dan el mismo valor, así que
            // sin esto cada diploma ya impreso dejaría de verificar el día del despliegue.
            services.AddSingleton<ICertificateIdSigner>(sp => new HttpCertificateIdSigner(
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<IOptions<AcademySettings>>(),
                new LazyCertificateIdSigner(sp.GetRequiredService<CertificateSigningKeyProvider>())));
        }
        else
        {
            services.AddSingleton<ICertificateIdSigner, LazyCertificateIdSigner>();
        }
        services.AddSingleton<ICertificateService>(sp =>
            new StubCertificateService(
                sp.GetRequiredService<ICourseCatalogProvider>(),
                sp.GetRequiredService<IEnrollmentService>(),
                sp.GetRequiredService<ICertificateIdSigner>(),
                null,
                sp.GetRequiredService<IJsonEntityStore>()));

        // La matrícula por la puerta (010-educacion-matricula): el registro que anota lo que cierra el orquestador de
        // Educación. Hay destino sólo si el despliegue dice dónde vive (Synergos:Educacion:BaseUrl, la misma clave con la
        // que la puerta lo encuentra); sin él, el registro contesta «no disponible» y nada sale a la red.
        var educacion = builder.Config.GetSection("Synergos:Educacion");
        var hayOrquestador = !string.IsNullOrWhiteSpace(educacion["BaseUrl"]);
        if (hayOrquestador)
        {
            services.AddClienteDelArbolDeServicios(
                RegistroDeMatriculasDeLaPuerta.ClientName, DestinoDelArbol.De(educacion, educacion["BaseUrl"]!, 10));
        }
        services.AddSingleton(sp => new RegistroDeMatriculasDeLaPuerta(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<IMatriculasDeLaPuerta>(),
            sp.GetRequiredService<IEnrollmentService>(),
            sp.GetRequiredService<IOptionsMonitor<PuertaSettings>>(),
            sp.GetRequiredService<ILogger<RegistroDeMatriculasDeLaPuerta>>(),
            hayOrquestador));

        // La OFERTA de cada curso, al mismo orquestador: sin destino, publicar un curso no sale a la red. Diez segundos,
        // porque quien espera es el editor que publica, y una oferta que no salió se repara republicando.
        if (hayOrquestador)
        {
            services.AddClienteDelArbolDeServicios(
                PublicadorDeOfertasDeCursos.ClientName, DestinoDelArbol.De(educacion, educacion["BaseUrl"]!, 10));
        }
        services.AddSingleton<IPublicadorDeOfertasDeCursos>(sp => new PublicadorDeOfertasDeCursos(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<ILogger<PublicadorDeOfertasDeCursos>>(),
            hayOrquestador));
        services.AddSingleton<IAcademiaEnElContenido, AcademiaEnElContenido>();

        // La devolución del personal (lote 8, 010-P2 B): por el reenvío de la puerta, sin cliente propio, como la de la
        // Tienda.
        services.AddSingleton<DevolucionesDeMatriculas>();

        // Se dispara al publicar y al retirar, NUNCA al arrancar (ADR 0013).
        builder.AddNotificationAsyncHandler<ContentPublishedNotification, OfertaDeCursoAlPublicar>();
        builder.AddNotificationAsyncHandler<ContentUnpublishedNotification, OfertaDeCursoAlRetirar>();
        builder.AddNotificationAsyncHandler<ContentMovedToRecycleBinNotification, OfertaDeCursoAlRetirar>();
        builder.AddNotificationAsyncHandler<ContentDeletedNotification, OfertaDeCursoAlRetirar>();
    }
}
