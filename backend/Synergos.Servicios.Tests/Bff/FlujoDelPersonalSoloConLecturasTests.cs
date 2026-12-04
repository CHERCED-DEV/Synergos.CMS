using Synergos.Bff.Core.Flow;
using Synergos.Bff.Pasos;
using Synergos.Bff.Pasos.Http;

namespace Synergos.CMS.Tests.Bff;

/// <summary>
/// NB-13 (D-011-R3): un flujo del PERSONAL puede declarar sólo lecturas —una consulta, como la agenda del día—, sin fases y
/// sin sagas. Cualquier otro flujo sigue necesitando una fase.
/// </summary>
public sealed class FlujoDelPersonalSoloConLecturasTests
{
    private sealed class SinRed : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("Validar no llama a nadie.");
    }

    private static string Consulta(bool delPersonal) => $$"""
        {
          "clave": "muestra.consulta",
          {{(delPersonal ? "\"acceso\": \"personal\"," : string.Empty)}}
          "entrada": ["quien"],
          "tipos": {
            "quien": { "de": "sujeto" },
            "servicio": { "tipo": "ref", "kind": "muestra.servicio" },
            "desde": "instante",
            "hasta": "instante"
          },
          "lecturas": {
            "detalle": { "entrada": ["servicio", "desde", "hasta"], "pasos": ["hallar", "reservas"], "salida": ["reservas"] }
          },
          "fases": {},
          "pasos": {
            "hallar": { "tipo": "booking.hallar", "lee": ["servicio"], "escribe": ["recursoId"], "motivo": "sin agenda" },
            "reservas": { "tipo": "booking.reservas", "lee": ["recursoId", "desde", "hasta"], "escribe": ["reservas"] }
          }
        }
        """;

    private static IReadOnlyList<string> Errores(string json)
    {
        var flujo = FlujoDef.Leer(json);
        var puertos = new PuertosHttp(new SinRed());
        var registro = PasosComunes.Registro(puertos);
        var binding = new BindingDeFlujo(flujo, TiposDeValor.Con(new TipoContacto(), new TipoReservasDeLaAgenda()),
            registro, new DeshacerComun(puertos, puertos, puertos, puertos, []).Tipos);
        return FlowValidator.Validar(flujo, registro, ContratoDelFlujo.De(binding, flujo.Fases.Select(f => f.Nombre).ToList()));
    }

    [Fact]
    public void Un_flujo_del_personal_solo_con_lecturas_arranca()
    {
        var errores = Errores(Consulta(delPersonal: true));
        Assert.True(errores.Count == 0, string.Join(Environment.NewLine, errores));
    }

    [Fact]
    public void Un_flujo_que_no_es_del_personal_sigue_necesitando_una_fase()
        => Assert.Contains(Errores(Consulta(delPersonal: false)), e => e.Contains("no declara ninguna fase", StringComparison.Ordinal));
}
