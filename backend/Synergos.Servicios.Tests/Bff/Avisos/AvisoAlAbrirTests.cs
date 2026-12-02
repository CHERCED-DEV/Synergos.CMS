using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Synergos.Bff.Core;
using Synergos.Bff.Core.Flow;
using Synergos.Bff.Pasos;
using Synergos.CMS.Tests.Architecture;
using Synergos.CMS.Tests.Bff.FlujoDeMuestra;
using Synergos.Shared;

namespace Synergos.CMS.Tests.Bff.Avisos;

/// <summary>
/// NN-27 del núcleo (resuelta en D-011-R2): la fase que ABRE lee lo efímero que declara —el contacto del aviso— y lo declara
/// en su contrato, para que la puerta se lo mande. Un flujo de una sola fase (una cancelación) puede avisar. Contra
/// <c>Api.Notifications</c> y <c>Api.Audit</c> REALES.
/// </summary>
/// <remarks>
/// <para>Las dos cautelas del núcleo (001): lo efímero de «abrir» no se guarda en la saga, y abrir otra vez con la misma llave
/// tras un 500 no manda el aviso dos veces (lo manda con la llave fija de <c>notifications.avisar</c>).</para>
/// <para>Las fases que continúan no cambian: las prueban, sin tocarlas, las de la cita de Salud y las de la reserva.</para>
/// </remarks>
public sealed class AvisoAlAbrirTests
{
    private const string Llave = "llave-del-aviso-al-abrir";
    private const string Correo = "ana@ejemplo.co";
    private const string Flujo = "muestra.aviso-al-abrir";
    private static readonly object Cuerpo = new { total = new { amount = 50_000m, currency = "COP" } };

    [Fact]
    public async Task Un_flujo_de_una_fase_avisa_al_abrir_con_el_contacto_de_la_puerta()
    {
        await using var c = await Muestra.Arrancar();

        var (estado, saga) = await c.Abrir("a-1", conContacto: true);

        Assert.True(estado == HttpStatusCode.Created, saga.ToString());
        var entrega = Assert.Single(await c.Entregas());
        Assert.Equal("muestra.aviso-al-abrir", entrega.GetProperty("templateKey").GetString());
        Assert.Equal(Correo, entrega.GetProperty("address").GetString());
        Assert.Equal($"Abriste {saga.GetProperty("numero").GetString()}", entrega.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task Sin_contacto_abre_igual_y_no_avisa()
    {
        await using var c = await Muestra.Arrancar();

        var (estado, saga) = await c.Abrir("a-1", conContacto: false);

        Assert.True(estado == HttpStatusCode.Created, saga.ToString());
        Assert.Equal("Completed", saga.GetProperty("estado").GetString());
        Assert.Empty(await c.Entregas());
    }

    /// <summary>Cautela 1 (ADR 0140 F3): el contacto de «abrir» no queda en ningún fichero del orquestador, ni en la saga.</summary>
    [Fact]
    public async Task El_contacto_de_abrir_no_se_guarda_en_la_saga()
    {
        await using var c = await Muestra.Arrancar();

        var (estado, saga) = await c.Abrir("a-1", conContacto: true);

        Assert.True(estado == HttpStatusCode.Created, saga.ToString());
        Assert.NotEmpty(c.FicherosDelOrquestador());
        Assert.Empty(c.FicherosQueContienen(Correo));
        Assert.Empty(c.FicherosQueContienen("Consultorio de prueba"));
    }

    /// <summary>Cautela 2: abrir, un 500 después del aviso, abrir otra vez con la MISMA llave: el aviso sale una sola vez.</summary>
    [Fact]
    public async Task Abrir_otra_vez_tras_un_500_no_manda_el_aviso_dos_veces()
    {
        await using var c = await Muestra.Arrancar(caeLaPrimeraVez: true);

        var (primero, _) = await c.Abrir("a-1", conContacto: true);
        var (segundo, saga) = await c.Abrir("a-1", conContacto: true);

        Assert.Equal(HttpStatusCode.InternalServerError, primero);
        Assert.True(segundo == HttpStatusCode.Created, saga.ToString());
        Assert.Single(await c.Entregas());
    }

    /// <summary>El contrato de «abrir» declara la cabecera del contacto sólo si la fase que abre lo lee: la puerta la manda.</summary>
    [Fact]
    public void El_contrato_de_abrir_declara_el_contacto_solo_si_la_fase_lo_lee()
    {
        var reservas = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            Proyectos.Raiz(), "Synergos.CMS.Web", "docs", "contracts", "openapi", "Synergos.Bff.Reservas.json"))).RootElement;
        string[] Cabeceras(string ruta) => reservas.GetProperty("paths").GetProperty(ruta).GetProperty("post").GetProperty("parameters")
            .EnumerateArray().Select(p => p.GetProperty("name").GetString()!).ToArray();

        Assert.Contains(CabecerasDeLaPuerta.Contacto, Cabeceras("/v1/flujos/reservas.cancelacion"));
        Assert.DoesNotContain(CabecerasDeLaPuerta.Contacto, Cabeceras("/v1/flujos/reservas.servicio"));
        Assert.Contains(CabecerasDeLaPuerta.Contacto, Cabeceras("/v1/flujos/reservas.servicio/{id}/cerrar"));
    }

    /// <summary>Un paso de la muestra que se cae (excepción, un 500) la primera vez que corre, si se lo piden.</summary>
    private sealed class CaeAPedido(bool caeLaPrimeraVez) : IPaso
    {
        private int _veces;

        public string Tipo => "muestra.cae-a-pedido";
        public int Lecturas => 1;
        public int Escrituras => 0;
        public LlaveRequerida Llave => LlaveRequerida.Ninguna;
        public IReadOnlyList<Type> TiposDeEscritura => [];

        public Task<SalidaDePaso> EjecutarAsync(EntradaDePaso entrada, CancellationToken ct)
            => caeLaPrimeraVez && Interlocked.Increment(ref _veces) == 1
                ? throw new InvalidOperationException("La muestra se cae aquí la primera vez, después de avisar.")
                : Task.FromResult(SalidaDePaso.Sigue());
    }

    private sealed class Muestra : IAsyncDisposable
    {
        private readonly string _raiz = Path.Combine(Path.GetTempPath(), "aviso-al-abrir-" + Guid.NewGuid().ToString("N"));
        private readonly string _buzon = Path.Combine(Path.GetTempPath(), "aviso-al-abrir-buzon-" + Guid.NewGuid().ToString("N"));
        private WebApplication? _app;

        private Muestra()
            => Capacidades = new ArnesDeCapacidades()
                .Levanta<Synergos.Api.Notifications.Contracts.SaveTemplateRequest>("notifications", ("Notifications:Pickup:Directory", _buzon))
                .Levanta<Synergos.Api.Audit.Contracts.AuditEntryResponse>("audit");

        public ArnesDeCapacidades Capacidades { get; }

        public HttpClient Cliente { get; private set; } = null!;

        public static async Task<Muestra> Arrancar(bool caeLaPrimeraVez = false)
        {
            var c = new Muestra();
            try
            {
                await c.PublicarPlantilla();
                var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
                builder.WebHost.UseTestServer();
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["muestra:Flujos:Carpeta"] = Path.Combine(Proyectos.Dir("Synergos.Servicios.Tests"), "Bff", "Avisos", "al-abrir"),
                    ["muestra:Storage:Root"] = c._raiz,
                    ["Muestra:ApiKey"] = Llave,
                });
                builder.Services.AddSingleton<IHttpClientFactory>(c.Capacidades);
                builder.AddCorrelation();
                builder.AddOrquestadorDeclarado(ArranqueDeLaMuestra.Vocabulario, typeof(AvisoAlAbrirTests).Assembly, new CaeAPedido(caeLaPrimeraVez));
                c._app = builder.Build();
                c._app.UseCorrelation();
                c._app.UseSharedKeyAuth(c._app.Configuration["Muestra:ApiKey"]);
                c._app.MapFlujosDeclarados();
                await c._app.StartAsync();
                c.Cliente = c._app.GetTestClient();
                c.Cliente.DefaultRequestHeaders.Add("X-Synergos-Key", Llave);
                return c;
            }
            catch
            {
                await c.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Cliente?.Dispose();
            if (_app is not null) await _app.DisposeAsync();
            Capacidades.Dispose();
            foreach (var carpeta in new[] { _raiz, _buzon })
            {
                try { if (Directory.Exists(carpeta)) Directory.Delete(carpeta, recursive: true); }
                catch (IOException) { /* un temporal con un fichero aún abierto */ }
            }
        }

        private async Task PublicarPlantilla()
        {
            using var notifications = Capacidades.CreateClient("notifications");
            using var peticion = new HttpRequestMessage(HttpMethod.Post, "v1/templates")
            {
                Content = JsonContent.Create(new
                {
                    key = "muestra.aviso-al-abrir", channel = "Email", subject = "Abriste {numero}",
                    body = "<p>Hola {nombre}: abriste {numero} en {sitio} por {total}. Míralo en {enlace}.</p>",
                }),
            };
            peticion.Headers.Add("Idempotency-Key", "plantilla-aviso-al-abrir");
            using var r = await notifications.SendAsync(peticion);
            Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        }

        public async Task<(HttpStatusCode Estado, JsonElement Cuerpo)> Abrir(string llave, bool conContacto)
        {
            var peticion = new HttpRequestMessage(HttpMethod.Post, $"v1/flujos/{Flujo}") { Content = JsonContent.Create(Cuerpo) };
            peticion.Headers.Add("Idempotency-Key", llave);
            peticion.Headers.TryAddWithoutValidation(CabecerasDeLaPuerta.Sujeto, "muestra.paciente:u-1");
            if (conContacto)
            {
                var contacto = JsonSerializer.Serialize(new { correo = Correo, nombre = "Ana", enlace = "https://sitio.ejemplo/", sitio = "Consultorio de prueba" });
                peticion.Headers.TryAddWithoutValidation(CabecerasDeLaPuerta.Contacto, Base64Url.EncodeToString(Encoding.UTF8.GetBytes(contacto)));
            }
            using (peticion)
            {
                using var r = await Cliente.SendAsync(peticion);
                var texto = await r.Content.ReadAsStringAsync();
                if (string.IsNullOrWhiteSpace(texto)) return (r.StatusCode, default);
                return (r.StatusCode, texto.TrimStart() is ['{' or '[', ..] ? JsonDocument.Parse(texto).RootElement.Clone() : JsonSerializer.SerializeToElement(texto));
            }
        }

        public async Task<IReadOnlyList<JsonElement>> Entregas()
        {
            using var notifications = Capacidades.CreateClient("notifications");
            var pagina = await notifications.GetFromJsonAsync<JsonElement>("v1/deliveries?toKind=muestra.paciente&toId=u-1");
            return pagina.GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList();
        }

        public IReadOnlyList<string> FicherosDelOrquestador()
            => Directory.Exists(_raiz) ? Directory.EnumerateFiles(_raiz, "*", SearchOption.AllDirectories).ToList() : [];

        public IReadOnlyList<string> FicherosQueContienen(string texto)
            => FicherosDelOrquestador().Where(f => File.ReadAllText(f).Contains(texto, StringComparison.Ordinal)).ToList();
    }
}
