using Microsoft.Extensions.Options;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Interfaces.Moderacion;
using Synergos.CMS.Web.Services;
using Synergos.CMS.Web.Services.Catalog;
using Synergos.CMS.Web.Services.Lecturas;
using Synergos.CMS.Web.Services.Moderacion;

namespace Synergos.CMS.Web.Composers;

public sealed partial class SeamComposer
{
    private static void ComposeSocial(IUmbracoBuilder builder)
    {
        var services = builder.Services;

        // La configuración de negocio de la red editorial (ADR 0137, escala #196): dónde vive su API,
        // por sitio. La lee el resolver del elemento.
        services.AddSeccionDeNegocio<BlogsFeatureSettings, NegocioDeBlogs>(
            builder.Config.GetSection("Synergos:Features:Blogs"));

        // OLA 3 Blogs — red social (doc blogs-app-spec). Seams stub-first, aditivos
        // (no tocan Booking/Travel/Shop). ADR 0002 (Application pura, sin Umbraco) +
        // ADR 0075 (seam con tests canónicos). Reusa ICommentRepository EXISTENTE
        // para los comentarios del post (BlogsController deriva un nodeId estable del
        // id string del post) — no se crea otro seam de comentarios.
        //   - IContentStream: ABSTRACCIÓN REUSABLE de feed/contenido (Actor-Verb-Object,
        //     ActivityStreams 2.0). Genérica por Kind (post|article|lesson…) para que
        //     EDUCACIÓN la reuse por polimorfismo (filtrando Kind=lesson) sin instanciar
        //     Blogs ni copiar su schema. El stub compone ISocialGraphService (feed
        //     "Siguiendo") + IReactionService (métricas) — DIP, no duplica estado.
        //   - ISocialGraphService: grafo dirigido asimétrico (follow/unfollow idempotente,
        //     followers/following + conteos). Estado en memoria del proceso.
        //   - IReactionService: reacciones/likes por item (toggle idempotente por
        //     (actor,objeto), conteos por tipo + estado-por-usuario). Estado en memoria.
        //   - ISocialProfileProjection: Member → perfil social (handle/bio/banner) para
        //     el header del perfil. Stub sobre el catálogo sembrado.
        // Durabilidad (ADR 0105): el grafo, las reacciones y los posts creados viven tras el
        // store con namespace propio. El stub de ContentStream pide el StubReactionService
        // concreto para leer conteos en UNA pasada: registramos el concreto y lo exponemos
        // bajo la interfaz (composición manual).
        //
        // La siembra NO se escribe en boot (ADR 0013): un documento ausente cae al seed, y la
        // primera mutación escribe uno que desde entonces GANA sobre él. Es lo que hace que
        // dejar de seguir a alguien sembrado sobreviva un reinicio en vez de re-sembrarse.
        //
        // INotificationFeed y ISocialProfileProjection siguen igual a propósito: ninguno
        // guarda estado propio. El feed de notificaciones se DERIVA del grafo y de las
        // reacciones, así que hacer durables esos dos lo hizo durable por composición; darle
        // store propio duplicaría justo el estado que existe para no duplicar.
        //
        // La semilla de la demo (posts, perfiles, seguidos y reacciones) se sirve SÓLO con
        // Synergos:DevSeed:Enabled (012-blogs-social, I0, P2 A). Antes «un documento ausente cae
        // al seed» valía en todo entorno, producción incluida, y la red mostraba a cuatro personas
        // que no existen. Una sola pieza lo decide y la reciben los cinco stubs.
        services.AddSingleton(sp =>
            SemillaDeLaRed.Segun(sp.GetRequiredService<IOptions<DevSeedSettings>>().Value.Enabled));
        services.AddSingleton(sp =>
            new StubReactionService(
                sp.GetRequiredService<IJsonEntityStore>(),
                StubReactionService.DefaultResourceType,
                sp.GetRequiredService<SemillaDeLaRed>()));
        services.AddSingleton<IReactionService>(sp => sp.GetRequiredService<StubReactionService>());
        services.AddSingleton<ISocialGraphService>(sp =>
            new StubSocialGraphService(
                sp.GetRequiredService<IJsonEntityStore>(),
                StubSocialGraphService.DefaultResourceType,
                sp.GetRequiredService<SemillaDeLaRed>()));
        // ── EJE 1 · el catálogo de Social: de dónde salen los posts (#146) ──────────
        //
        // Social tenia DOS lectores de «un post», y eso es lo que el ticket midio:
        // DefaultBlogQuery lee postPage desde siempre y sirve las vistas Razor, pero la APP
        // social entera —BlogsController: el feed, el detalle, explore, guardados— lee de
        // IContentStream, cuyo default sirve SocialDemoSeed.Posts: CINCO posts cableados en C#.
        // O sea que publicar un post que la app viera exigia un despliegue.
        //
        // Se SIEMBRA y no se reemplaza, que es la decision del ticket. Un adaptador que sirviera
        // el feed leyendo el arbol de contenido tendria que contestar que pasa con lo que se
        // publica DESDE la app (IContentStream.CreateAsync, que BlogsController llama), y esa
        // pregunta es de producto. Sembrar deja las dos cosas conviviendo y reusa una mecanica
        // ya probada: es lo mismo que Educacion hace con el cuerpo de sus lecciones (#100).
        //
        // Rollback de una linea y sin redespliegue: `Synergos:Catalog:Sources:Social = demo`.
        //
        // Singleton por lo mismo que las otras siete fuentes: UmbracoSocialContentSource solo
        // sostiene IUmbracoContextAccessor (un ACCESSOR, que resuelve el contexto por llamada),
        // IOptionsMonitor e ILogger. Ninguno es Scoped, asi que no hay dependencia cautiva.
        services.AddSingleton<UmbracoSocialContentSource>(sp =>
            ActivatorUtilities.CreateInstance<UmbracoSocialContentSource>(sp));
        services.AddSingleton<ICatalogSource<AuthoredPost>>(sp =>
            sp.GetRequiredService<UmbracoSocialContentSource>());

        services.AddSingleton<StubContentStream>(sp =>
            new StubContentStream(
                sp.GetRequiredService<ISocialGraphService>(),
                sp.GetRequiredService<StubReactionService>(),
                null,
                sp.GetRequiredService<IJsonEntityStore>(),
                StubContentStream.DefaultResourceType,
                sp.GetRequiredService<SemillaDeLaRed>()));

        // El decorador envuelve al stub y NO lo sustituye: el stub sigue siendo el almacen del
        // feed —lo que se publica desde la app vive ahi— y el decorador solo mete lo autorado.
        // Y por fuera, lo que la moderación retiró no sale en ningún feed, ni en el catálogo, ni por su id
        // (012-blogs-social, I5).
        services.AddSingleton(sp => new StreamSinRetirados(
            IsCmsSource(sp, UmbracoSocialContentSource.Vertical)
                ? new CatalogContentStream(
                    sp.GetRequiredService<ICatalogSource<AuthoredPost>>(),
                    sp.GetRequiredService<IJsonEntityStore>(),
                    sp.GetRequiredService<StubContentStream>())
                : sp.GetRequiredService<StubContentStream>(),
            sp.GetRequiredService<IRegistroDeRetirados>()));
        // Y por fuera, las lecciones de Educación salen firmadas por su instructor, con el nombre del catálogo de cursos:
        // el stream sólo nombra los perfiles de la red y las firmaba con el id («ins-elena») (D-VERT-1). El catálogo de
        // cursos siembra y lee sus lecciones en StreamSinRetirados, por debajo de este decorador: si lo hiciera por
        // encima, sembrar le preguntaría al catálogo, que espera a que termine la siembra.
        // Y una lección sólo sale si algún curso del catálogo la referencia (D-VERT-2.4b): cuando el texto de un curso cambia,
        // la lección vieja queda en el stream sin curso, con su texto viejo y un autor que el catálogo ya no conoce.
        // Y «Para ti» con un solo orden por fecha y nunca más de 3 lecciones seguidas mientras queden artículos, paginado
        // con un cursor que lleva el instante de la primera página (D-016-F1, B1). Lee el feed entero hasta su techo, por
        // encima de las lecciones sin curso (que no cuentan) y por debajo de los nombres de los instructores: así sólo se
        // nombran las de la página, no las 34 que lee para ordenar.
        services.AddOptions<FeedEquilibradoSettings>()
            .Bind(builder.Config.GetSection(FeedEquilibradoSettings.Seccion));
        services.AddSingleton<IContentStream>(sp => new AutoresDeLasLecciones(
            new FeedEquilibrado(
                new LeccionesConSuCurso(
                    sp.GetRequiredService<StreamSinRetirados>(),
                    () => sp.GetRequiredService<ICourseCatalogProvider>()),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<IOptions<FeedEquilibradoSettings>>().Value.Techo,
                techo => sp.GetRequiredService<ILogger<FeedEquilibrado>>().LogWarning(
                    "«Para ti» pasa del techo de {Techo} publicaciones: las que el almacén sembró antes quedan fuera del feed.",
                    techo)),
            () => sp.GetRequiredService<ICourseCatalogProvider>()));
        // Y con el contenido del CMS, quien firma los artículos tiene perfil en la red (012-blogs-social, vuelta de valor).
        services.AddSingleton<ISocialProfileProjection>(sp =>
        {
            var deSiempre = new StubSocialProfileProjection(sp.GetRequiredService<SemillaDeLaRed>());
            return IsCmsSource(sp, UmbracoSocialContentSource.Vertical)
                ? new PerfilesConLosAutoresDelCms(deSiempre, sp.GetRequiredService<ICatalogSource<AuthoredPost>>())
                : deSiempre;
        });

        // OLA 6 Blogs (doc 21 §2.3) — app social completa sobre el motor social ya
        // vivo. Aditivo (no toca los otros dominios). El único seam NUEVO es el
        // centro de notificaciones; el resto reusa lo existente:
        //   - INotificationFeed: DERIVA notificaciones dirigidas (follow/reacción/
        //     mención) del grafo + reacciones vivos — sin store paralelo (compone el
        //     StubReactionService concreto para leer las reacciones por objeto, misma
        //     técnica que StubContentStream). Stateless → singleton.
        //   - DMs reusan IMessagingService (contexto "dm"); guardados reusan
        //     IUserCollection (colección "saved"); explore/trending + long-form
        //     (Kind=article) reusan IContentStream + IReactionService; el studio
        //     compone grafo + reacciones. Todo vía BlogsController.
        // La data de demo de DMs/guardados vive en seams GENÉRICOS y DURABLES que comparten
        // otros dominios, así que NO se siembra acá: ni en el ctor de la mensajería ni desde
        // un hosted service al arrancar (ADR 0013). La siembra POST /dev/seed-blogs-demo,
        // detrás de Synergos:DevSeed:Enabled. Hasta el #176 la sembraba un hosted service en
        // cada arranque y en todo entorno, producción incluida.
        // Quien sale en una notificación sale por su cara pública: su nombre en el texto y su
        // llave en el id, nunca su correo (012, I0).
        services.AddSingleton<INotificationFeed>(sp =>
            new StubNotificationFeed(
                sp.GetRequiredService<ISocialGraphService>(),
                sp.GetRequiredService<StubReactionService>(),
                null,
                sp.GetRequiredService<SemillaDeLaRed>(),
                sp.GetRequiredService<IIdentidadPublica>()));

        // 012-blogs-social, I4 — Blogs en las lecturas genéricas (api/lecturas/blogs/…), sobre los mismos seams que
        // BlogsController, cuyas lecturas de Explorar, los guardados y los mensajes quedan interinas:
        //   - el catálogo: el stream de la red (lo del CMS y lo de los miembros), con cada publicación por su cara
        //     pública, los comentarios de su hilo y, por petición, sus reacciones y la de quien lee;
        //   - las colecciones: la genérica con la clave de Blogs (los guardados son la colección «saved»);
        //   - los mensajes: los hilos de contexto «dm», con la contraparte por su nombre público.
        // Transient, como los de la tienda: cada uno envuelve servicios ya registrados.
        services.AddTransient<ILecturaDelCatalogo>(sp => new LecturaDelCatalogoDeBlogs(
            CatalogoDeBlogs.Lectura(
                new FuenteDeLaRed(sp.GetRequiredService<IContentStream>()),
                sp.GetRequiredService<IIdentidadPublica>(),
                sp.GetRequiredService<IOptionsMonitor<CatalogSettings>>().CurrentValue,
                ComentariosDelHilo(sp.GetRequiredService<ICommentReader>())),
            sp.GetRequiredService<IReactionService>(),
            sp.GetRequiredService<IMemberAccessGate>()));
        services.AddTransient<ILecturaDeColecciones>(sp => new LecturaDeColeccionesDeBlogs(
            sp.GetRequiredService<IUserCollection>(),
            sp.GetServices<ILecturaDelCatalogo>()));
        services.AddTransient<IContextoDeMensajes, ContextoDeMensajesDeBlogs>();

        // 012-blogs-social, I5 — lo de la red que se puede denunciar: una publicación y un comentario.
        services.AddTransient<ITipoModerable, PublicacionesModerables>();
        services.AddTransient<ITipoModerable, ComentariosModerables>();
        services.AddTransient<ITipoModerable, MensajesModerables>();
    }

    /// <summary>Cuántos comentarios aprobados tiene el hilo de una publicación, el mismo que cuenta la interina.</summary>
    private static Func<ContentStreamItem, int> ComentariosDelHilo(ICommentReader comentarios)
        => publicacion => comentarios.GetApprovedForNode(HiloDeUnaPublicacion.Nodo(publicacion)).Count;
}
