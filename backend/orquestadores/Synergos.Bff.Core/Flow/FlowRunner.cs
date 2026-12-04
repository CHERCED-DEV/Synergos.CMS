using Microsoft.Extensions.Logging;
using Synergos.Core;

namespace Synergos.Bff.Core.Flow;

/// <summary>
/// El intérprete de un flujo declarado: da sus pasos en orden y anota cómo deshacer cada uno.
/// </summary>
/// <typeparam name="TSaga">La saga del dominio.</typeparam>
/// <remarks>
/// <para><b>Hace HACIA ADELANTE lo que cada <c>*Flow.cs</c> escribía a mano, y nada de deshacer.</b>
/// Deshacer sigue siendo <see cref="SagaEngine{TSaga}.CompensateAsync"/> con el
/// <see cref="ICompensationExecutor{TSaga}"/> del dominio, intactos: el intérprete sólo deja los
/// mismos datos que dejaba el flujo imperativo —las mismas compensaciones, con los mismos kinds y
/// objetivos, en el mismo instante—, así que una saga guardada antes se deshace igual después, y al
/// revés.</para>
///
/// <para><b>Las reglas que antes eran comentarios, ahora son el código de una vez:</b></para>
/// <list type="bullet">
///   <item>La saga nace justo antes del primer tramo que reserva algo. Lo de antes —revisar,
///   cotizar— rechaza sin saga: un precio que no se pudo cotizar no deja una compra deshecha de
///   más.</item>
///   <item>Cada reserva se anota compensable EN EL ACTO, con su <c>antes</c>, y se guarda: si el
///   proceso se cae en la línea cuatro, las tres primeras ya tienen quién las suelte.</item>
///   <item>Cerrar una reserva le cambia el carácter a su compensación (<c>antes</c> →
///   <c>despues</c>) en el acto, también dentro del bloque: si el consumo falla en la tercera
///   butaca, las dos primeras ya tienen la compensación buena. Si el cierre produjo su propio
///   objetivo (<see cref="SalidaDePaso.Cierra"/>), la de después es sobre ése.</item>
///   <item>Cada reserva se guarda y se lee por el nombre del paso que la hizo: un flujo puede
///   llevar varias únicas —la hora y el cobro— y varias por ítem, y cada una se cierra y se
///   deshace por su lado.</item>
///   <item>Sólo se continúa una saga <c>Running</c>. Las guardas con los códigos de cada dominio
///   son de la fachada; ésta es la red para la fachada que se las olvide, porque continuar una
///   saga ya completada volvería a consumir lo consumido.</item>
///   <item>Un paso que falla después de nacer la saga la deshace con su motivo y devuelve el
///   rechazo ORIGINAL de la capacidad. Salvo uno con <c>al_fallar: seguir</c>, que el validador
///   sólo admite después del último cierre: ése se anota —la saga y el código, nada más— y la
///   fase sigue, porque ya no queda nada que deshacer y deshacer devolvería una compra hecha.</item>
///   <item>Un paso que reserva con <c>omitir_si_cero</c> no corre cuando ese monto es cero: no reserva
///   nada, deja nulo lo que escribiría, y su cierre se salta solo (la regla de la reserva que nunca
///   se hizo). Es lo gratis, que <c>Api.Payments</c> rechaza como cobro.</item>
///   <item>Lo efímero de una fase (<see cref="IFlowBinding{TSaga}.Efimera"/>) lo tiene que poner la
///   fachada antes del primer paso, y vive sólo en el contexto de esa llamada.</item>
///   <item>Al terminar la última fase, la saga queda <c>Completed</c> y lo que estaba armado,
///   hecho: el barrido no tiene nada que intentar.</item>
///   <item><b>Una saga, un turno.</b> Cada fase corre con el MISMO arriendo con el que se deshace
///   una saga (<see cref="ISagaLease"/>, #34), tomado antes de leerla y soltado al terminar. Así
///   ninguna fase se intercala con otra fase de la misma saga ni con su compensación —la del
///   barrido, la de abandono o la que pide quien compra—: sin turno, una fase escribía su copia en
///   memoria encima de lo que la otra decidió, y un cierre terminaba <c>Completed</c> sobre una
///   saga ya devuelta. Quien no consigue el turno recibe <see cref="Ocupada"/>, transitorio y sin
///   tocar nada; el arriendo vence solo, así que un proceso muerto a media fase no deja la saga
///   trabada.</item>
/// </list>
/// </remarks>
public sealed class FlowRunner<TSaga> where TSaga : class, ISaga<TSaga>
{
    /// <summary>El código con el que se rechaza continuar una saga que ya no está en curso.</summary>
    public const string NoEnCurso = "flow.not_running";

    /// <summary>
    /// El código con el que se rechaza una fase mientras otra operación tiene el turno de la saga.
    /// </summary>
    /// <remarks>
    /// <b>Transitorio (<c>Unavailable</c>) y no un conflicto</b>, como <c>compensation_in_flight</c>:
    /// no es que la fase no se pueda hacer, es que hay otra en curso. Quien lo recibe vuelve —el doble
    /// clic, el reintento tras un 504— y entonces encuentra la saga como la dejó la otra: completada
    /// (y la fachada contesta idempotente), deshecha, o en curso para seguir.
    /// </remarks>
    public const string Ocupada = "flow.busy";

    /// <summary>
    /// El código con el que se rechaza continuar, por OTRA fase, una saga que quedó en duda (001-P10 = A): lo que falta
    /// es repetir la fase en duda con la misma llave, o cancelarla.
    /// </summary>
    public const string EnDuda = "flow.fase_en_duda";

    private readonly SagaEngine<TSaga> _motor;
    private readonly IRegistroDePasos _pasos;
    private readonly FlujoDef _flujo;
    private readonly IFlowBinding<TSaga> _binding;
    private readonly TimeProvider _reloj;
    private readonly ILogger _log;

    /// <summary>La entrada que es el dueño en un flujo genérico (el sujeto de la puerta); nula en uno tipado.</summary>
    private readonly string? _sujeto;

    /// <param name="motor">La máquina de sagas del dominio.</param>
    /// <param name="pasos">Los pasos registrados.</param>
    /// <param name="flujo">La definición.</param>
    /// <param name="binding">Cómo la guarda la saga del dominio.</param>
    /// <param name="fases">Las fases que la fachada invoca, en orden: las mismas que declara al
    /// registrar el flujo. Tienen que ser las de la definición, así que una que no declaró no
    /// existe.</param>
    /// <param name="reloj">El reloj.</param>
    /// <param name="log">El log de la fachada.</param>
    /// <exception cref="InvalidOperationException">Si la definición no pasa <see cref="FlowValidator"/>
    /// contra estos pasos, este binding y estas fases: un intérprete no se construye sobre un flujo
    /// roto.</exception>
    public FlowRunner(
        SagaEngine<TSaga> motor, IRegistroDePasos pasos, FlujoDef flujo,
        IFlowBinding<TSaga> binding, IReadOnlyList<string> fases, TimeProvider reloj, ILogger log)
    {
        var errores = FlowValidator.Validar(flujo, pasos, ContratoDelFlujo.De(binding, fases));
        if (errores.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, errores));
        }

        _motor = motor;
        _pasos = pasos;
        _flujo = flujo;
        _binding = binding;
        _reloj = reloj;
        _log = log;
        _sujeto = flujo.Entrada.FirstOrDefault(n => flujo.Tipos?.GetValueOrDefault(n)?.Origen == OrigenDelValor.Sujeto);
    }

    /// <summary>
    /// El dueño de la corrida, para el paso que lo necesita (lote 6, <c>flow.leer-original</c>): el de la saga si ya
    /// nació, o el sujeto que entró si la fase que abre todavía no la sembró. Nulo sin saga ni sujeto (una lectura).
    /// </summary>
    private Ref? DuenoDe(Corrida corrida)
        => corrida.Saga is ISagaConDueno conDueno ? conDueno.Dueno
            : _sujeto is { } sujeto && corrida.Ctx.Has(sujeto) ? corrida.Ctx.Get<Ref>(sujeto) : null;

    /// <summary>Lo que una fase va llevando: la saga si ya nació, el contexto, y si hay algo sin guardar.</summary>
    private sealed class Corrida
    {
        public Corrida(string sagaId, Ref origen, FlowContext ctx, TSaga? saga)
        {
            SagaId = sagaId;
            Origen = origen;
            Ctx = ctx;
            Saga = saga;
        }

        public string SagaId { get; }
        public Ref Origen { get; }
        public FlowContext Ctx { get; }
        public TSaga? Saga { get; set; }
        public bool SinGuardar { get; set; }

        /// <summary>
        /// Las compensaciones de ítems soltados que no salieron (NV-2): completar no las marca hechas, porque
        /// marcarlas perdería en silencio el cupo que no se pudo soltar.
        /// </summary>
        public HashSet<string> Vivas { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Cómo terminó un paso o un bloque.</summary>
    private readonly record struct Desenlace(
        PasoResultado Control, Rejection? Rechazo, string? Motivo, bool Soltado = false, bool EnDuda = false)
    {
        public static Desenlace Sigue => new(PasoResultado.Continuar, null, null);

        /// <summary>El paso falló y su ítem se soltó: el bloque sigue con el siguiente.</summary>
        public static Desenlace SeSolto => new(PasoResultado.Continuar, null, null, Soltado: true);
    }

    /// <summary>El código cuando un bloque con <c>al_fallar: soltar</c> soltó TODOS sus ítems.</summary>
    /// <remarks>La fachada del dominio lo traduce al suyo (<c>viajes.nothing_fulfilled</c>).</remarks>
    public const string NadaCumplido = "flow.nada_cumplido";

    /// <summary>
    /// Ejecuta una fase. La primera ABRE la saga <paramref name="sagaId"/>; las demás la continúan.
    /// </summary>
    /// <param name="fase">El nombre de la fase.</param>
    /// <param name="sagaId">La saga. Quien llama ya resolvió su llave con <see cref="SagaEngine{TSaga}.Abrir"/>.</param>
    /// <param name="entrada">Lo que pone el llamador. En una fase que continúa se suma a lo que
    /// <see cref="IFlowBinding{TSaga}.Leer"/> reconstruye de la saga, y gana; pero el validador sólo
    /// cuenta con lo que el binding declara efímero para esa fase.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>La saga como quedó, o el rechazo ORIGINAL del paso que falló; <see cref="NoEnCurso"/>
    /// si una fase que continúa encuentra la saga en otro estado que <c>Running</c>;
    /// <see cref="Ocupada"/> si otra operación tiene el turno de la saga, o si una fase que abre la
    /// encuentra ya escrita por otra llamada con la misma llave.</returns>
    /// <exception cref="InvalidOperationException">Si la fase no existe, o si una fase que continúa
    /// no encuentra la saga: eso lo tiene que haber resuelto quien llama, con sus propios códigos de
    /// rechazo.</exception>
    public async Task<Result<TSaga>> EjecutarFaseAsync(
        string fase, string sagaId, FlowContext entrada, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entrada);

        // Cada línea de la fase —de cada paso y de cada llamada a una capacidad— lleva la saga y su número
        // (NB-9). También la que abre: el número es el de la saga que nace con esta llamada.
        using var ambito = AmbitoDeLaSaga.Abrir(_log, sagaId);

        var definicion = _flujo.Fase(fase);
        var abre = ReferenceEquals(definicion, _flujo.Fases[0]);

        // Lo efímero lo pone la fachada en cada llamada, aunque sea nulo: el validador aceptó las
        // lecturas de esta fase contando con ello, y es mejor saberlo antes de llamar a nadie.
        if (_binding.Efimera.GetValueOrDefault(fase) is { } efimera
            && efimera.Where(n => !entrada.Has(n)).ToList() is { Count: > 0 } sinPoner)
        {
            throw new InvalidOperationException(
                $"La fachada de «{_flujo.Clave}» declara que pone {string.Join(", ", sinPoner)} en «{fase}» y no lo pone.");
        }

        // El turno ANTES de leer: lo que se lee sin él puede haberlo cambiado otra operación cuando
        // esta escriba. Se suelta al salir, también si un paso lanza.
        using var turno = _motor.TomarTurno(sagaId);
        if (turno is null) return Result.Rejected<TSaga>(SinTurno(fase, sagaId));

        // La que abre no continúa nada: la llave ya la resolvió quien llama con SagaEngine.Abrir, y
        // la saga nace nueva. Si ya está escrita, otra llamada con la misma llave la abrió mientras
        // ésta esperaba su turno: abrirla otra vez pisaría lo que la otra dejó —quizá ya cerrado—, y
        // el reintento la resuelve con Abrir como cualquier llave usada.
        //
        // Salvo la que quedó EN DUDA en esta misma fase (001-P10 = A): un paso con llave dio un rechazo transitorio y la
        // saga sigue viva para repetirla. Se retoma con la entrada nueva y las MISMAS llaves de paso.
        var existente = _motor.Find(sagaId);
        var retoma = abre && existente is { Status: SagaStatus.Running } && string.Equals(_binding.FaseEnDuda(existente), fase, StringComparison.Ordinal);
        if (abre && existente is not null && !retoma) return Result.Rejected<TSaga>(SinTurno(fase, sagaId));

        var saga = abre ? existente : existente
            ?? throw new InvalidOperationException($"La fase «{fase}» continúa la saga {sagaId} y no existe.");

        if (saga is not null && saga.Status != SagaStatus.Running)
        {
            return Result.Rejected<TSaga>(Rejection.Conflict(NoEnCurso,
                $"La fase «{fase}» sólo continúa una saga en curso, y {sagaId} está {saga.Status}."));
        }

        // Otra fase no se intercala con la que quedó en duda: correrla sin ella cerraría lo que nunca se abrió del todo.
        if (saga is not null && _binding.FaseEnDuda(saga) is { } enDuda && !string.Equals(enDuda, fase, StringComparison.Ordinal))
        {
            return Result.Rejected<TSaga>(Rejection.Conflict(EnDuda,
                $"La saga {sagaId} quedó en duda en «{enDuda}»: repite «{enDuda}» con la misma llave, o cancélala, antes de «{fase}»."));
        }

        var ctx = abre ? Abrir(entrada) : Reconstruir(saga!).CopiarDe(entrada);
        var corrida = new Corrida(sagaId, Ref.Create(_flujo.Clave, sagaId), ctx, saga);
        var siembra = abre ? PrimerTramoQueReserva(definicion) : -1;

        for (var i = 0; i < definicion.Pasos.Count; i++)
        {
            if (i == siembra) Sembrar(corrida);

            var elemento = definicion.Pasos[i];
            var desenlace = elemento.ParaCada is { } bloque
                ? await BloqueAsync(bloque, corrida, ct)
                : await PasoAsync(_flujo.Pasos[elemento.Paso!], corrida, null, null, null, ct);

            if (desenlace.Rechazo is { } rechazo)
            {
                return desenlace.EnDuda && corrida.Saga is not null
                    ? DejarEnDuda(corrida, fase, rechazo)
                    : await FallarAsync(corrida, rechazo, desenlace.Motivo!, ct);
            }
            if (desenlace.Control == PasoResultado.SaltarFase) break;
        }

        // Una fase que abre y no reserva nada —o que saltó antes de reservar— igual deja su saga.
        if (corrida.Saga is null) Sembrar(corrida);

        return Terminar(corrida, fase, ultima: ReferenceEquals(definicion, _flujo.Fases[^1]));
    }

    /// <summary>
    /// Corre la fase que ABRE hasta antes de su primer tramo que reserva, sin saga, y devuelve el
    /// contexto: lo que esa fase sabría antes de apartar nada. Es la vista previa honesta de una
    /// compra —cotizar con su descuento, sumar la comisión— hecha con los MISMOS pasos y la MISMA
    /// definición que abrir, no con una copia.
    /// </summary>
    /// <param name="fase">La fase que abre: la primera de la definición.</param>
    /// <param name="entrada">Lo mismo que pondría la fachada al abrir.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>El contexto tras el último paso antes de reservar, o el rechazo ORIGINAL del paso que
    /// falló. No se escribe nada en ningún sitio: ni saga, ni turno, ni compensación.</returns>
    /// <remarks>
    /// <para><b>Se apoya en la misma premisa que abrir</b>: lo que va antes del primer tramo que reserva
    /// —revisar, cotizar— rechaza sin saga, porque no escribe en ninguna capacidad. Si no fuera así,
    /// abrir dejaría escrito algo que nadie deshace. Por eso anticipar se NIEGA a correr un paso con
    /// llave de idempotencia en ese tramo: pedir una llave es lo que hace un paso que escribe.</para>
    ///
    /// <para><b>No es una fase de la definición</b>, y no hace falta declararla: es el tramo de abrir
    /// que ya existe. Lo que se anticipa no se guarda; abrir lo vuelve a correr entero, así que una
    /// promoción que vence entre la vista previa y la compra la rechaza abrir, no esto.</para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">Si <paramref name="fase"/> no es la que abre, o si el
    /// tramo a anticipar tiene un paso con llave, que actúa sin ella (<see cref="IPaso.ActuaSinLlave"/>) o que cierra
    /// una reserva.</exception>
    public async Task<Result<FlowContext>> AnticiparAsync(string fase, FlowContext entrada, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entrada);

        var definicion = _flujo.Fase(fase);
        if (!ReferenceEquals(definicion, _flujo.Fases[0]))
        {
            throw new InvalidOperationException(
                $"Sólo se anticipa la fase que abre «{_flujo.Clave}»; «{fase}» continúa una saga que ya existe.");
        }

        var hasta = PrimerTramoQueReserva(definicion);
        var escriben = LoQueEscribeAntesDeReservar(definicion);
        if (escriben.Count > 0)
        {
            throw new InvalidOperationException(
                $"«{_flujo.Clave}» no se puede anticipar: antes de reservar corre {string.Join(", ", escriben)}, "
                + "que pide llave, actúa sin ella o cierra una reserva, y anticipar no escribe nada.");
        }

        var corrida = new Corrida(string.Empty, Ref.Create(_flujo.Clave, "anticipo"), Abrir(entrada), saga: null);
        for (var i = 0; i < hasta; i++)
        {
            var elemento = definicion.Pasos[i];
            var desenlace = elemento.ParaCada is { } bloque
                ? await BloqueAsync(bloque, corrida, ct)
                : await PasoAsync(_flujo.Pasos[elemento.Paso!], corrida, null, null, null, ct);

            if (desenlace.Rechazo is { } rechazo) return Result.Rejected<FlowContext>(rechazo);
            if (desenlace.Control == PasoResultado.SaltarFase) break;
        }

        return Result.Ok(corrida.Ctx);
    }

    /// <summary>
    /// Corre una lectura sin saga (núcleo, NB-3 de 011): sus pasos en orden, sobre lo que entra, y devuelve el
    /// contexto. No escribe nada en ningún sitio —ni saga, ni turno, ni compensación—, como anticipar.
    /// </summary>
    /// <param name="lectura">El nombre de la lectura en la definición.</param>
    /// <param name="entrada">Lo que pone la fachada: su entrada declarada.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>El contexto tras el último paso, o el rechazo ORIGINAL del paso que falló.</returns>
    /// <remarks>
    /// Que sus pasos no escriban en ninguna capacidad lo dijo el validador al arrancar
    /// (<see cref="FlowValidator"/>): ninguno reserva, cierra, pide llave ni avisa. Por eso puede correr sin dueño.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Si la definición no declara esa lectura.</exception>
    public async Task<Result<FlowContext>> LeerAsync(string lectura, FlowContext entrada, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entrada);
        var definicion = _flujo.LecturasDeclaradas.GetValueOrDefault(lectura)
            ?? throw new InvalidOperationException($"El flujo «{_flujo.Clave}» no declara la lectura «{lectura}».");

        var corrida = new Corrida(string.Empty, Ref.Create(_flujo.Clave, lectura), entrada, saga: null);
        foreach (var id in definicion.Pasos)
        {
            var desenlace = await PasoAsync(_flujo.Pasos[id], corrida, null, null, null, ct);
            if (desenlace.Rechazo is { } rechazo) return Result.Rejected<FlowContext>(rechazo);
            if (desenlace.Control == PasoResultado.SaltarFase) break;
        }

        return Result.Ok(corrida.Ctx);
    }

    /// <summary>Lo que contesta una fase que no consiguió el turno de su saga.</summary>
    private static Rejection SinTurno(string fase, string sagaId)
        => Rejection.Unavailable(Ocupada,
            $"Otra operación sobre {sagaId} está en curso y «{fase}» no se intercala con ella. "
            + "Vuelve a intentarlo en un momento: repetirla no duplica nada.");

    /// <summary>Lo que la fase que abre tiene al empezar: la entrada que puso la fachada.</summary>
    /// <exception cref="InvalidOperationException">Si la fachada no pone todo lo que el binding declara
    /// que pone al abrir: el validador aceptó la <c>entrada</c> contando con ello.</exception>
    private FlowContext Abrir(FlowContext entrada)
    {
        var faltan = _binding.PoneAlAbrir.Where(n => !entrada.Has(n)).ToList();
        if (faltan.Count > 0)
        {
            throw new InvalidOperationException(
                $"La fachada de «{_flujo.Clave}» declara que pone {string.Join(", ", faltan)} al abrir y no lo pone.");
        }
        return entrada;
    }

    /// <summary>Lo que la fase que continúa tiene al empezar: lo que el binding reconstruye.</summary>
    /// <exception cref="InvalidOperationException">Si no pone todo lo que declara: el validador
    /// aceptó lecturas contando con ello, y es mejor fallar acá —antes de llamar a nadie— que en
    /// el paso que lo lea, con la plata capturada.</exception>
    private FlowContext Reconstruir(TSaga saga)
    {
        var ctx = _binding.Leer(saga);
        var faltan = _binding.Reconstruye.Where(n => !ctx.Has(n)).ToList();
        if (faltan.Count > 0)
        {
            throw new InvalidOperationException(
                $"El binding de «{_flujo.Clave}» declara que reconstruye {string.Join(", ", faltan)} y no lo pone.");
        }
        return ctx;
    }

    /// <summary>
    /// Si la fase que abre se puede anticipar —cotizar—: si nada de lo que corre antes de reservar escribe en una
    /// capacidad. La misma regla con que <see cref="AnticiparAsync"/> se niega, para que quien mapea «cotizar» no la
    /// repita con otros datos.
    /// </summary>
    public bool SeAnticipa => _flujo.Fases.Count > 0 && LoQueEscribeAntesDeReservar(_flujo.Fases[0]).Count == 0;

    /// <summary>La fase en la que quedó en duda <paramref name="saga"/> (001-P10 = A), o nula.</summary>
    public string? FaseEnDuda(TSaga saga) => _binding.FaseEnDuda(saga);

    /// <summary>Los pasos que corren antes del primer tramo que reserva y escriben en una capacidad.</summary>
    private List<string> LoQueEscribeAntesDeReservar(FaseDef fase)
        => fase.Pasos.Take(PrimerTramoQueReserva(fase))
            .SelectMany(e => e.ParaCada?.Pasos ?? new[] { e.Paso! })
            .Select(id => _flujo.Pasos[id])
            .Where(p => _pasos.Para(p.Tipo) is var tipo
                        && (tipo!.Llave != LlaveRequerida.Ninguna || tipo.ActuaSinLlave || p.CierraReserva is not null))
            .Select(p => p.Id)
            .ToList();

    /// <summary>El índice del primer elemento que reserva, o el final de la fase si ninguno.</summary>
    private int PrimerTramoQueReserva(FaseDef fase)
    {
        for (var i = 0; i < fase.Pasos.Count; i++)
        {
            var ids = fase.Pasos[i].ParaCada?.Pasos ?? new[] { fase.Pasos[i].Paso! };
            if (ids.Any(id => _flujo.Pasos[id].Reserva is not null)) return i;
        }
        return fase.Pasos.Count;
    }

    private void Sembrar(Corrida corrida)
    {
        // La fase que abre y se retoma (001-P10 = A) ya tiene su saga, con lo que reservó antes de quedar en duda.
        if (corrida.Saga is not null) return;

        // Sin guardar: la guarda el primer paso que reserve, o el fallo que la deshaga. Es lo que
        // hacía el flujo imperativo, y guardarla acá añadiría una escritura que nadie leía.
        corrida.Saga = _binding.Crear(corrida.SagaId, corrida.Ctx, _reloj.GetUtcNow());
        corrida.SinGuardar = true;

        // Que la saga sepa leer cada reserva que el binding declara, AHORA: es el último momento en
        // que no hay nada reservado. Si no sabe, lanzaría al cerrar esa reserva —después de
        // capturar, con la compensación sin cambiar de carácter—. La ranura es del record del
        // dominio y el arranque no tiene una saga que preguntarle; ésta es la primera.
        foreach (var paso in _binding.Reservas.Keys) _ = Ledger(corrida).Legs(paso);
    }

    private async Task<Desenlace> BloqueAsync(ParaCadaDef bloque, Corrida corrida, CancellationToken ct)
    {
        // Los ítems se toman UNA vez, al entrar: el bloque reescribe la saga en cada vuelta, y
        // recorrer la lista nueva cada vez haría depender el recorrido de lo que el propio bloque
        // va cambiando.
        var items = Items(bloque, corrida);
        var soltados = 0;
        for (var indice = 0; indice < items.Count; indice++)
        {
            foreach (var id in bloque.Pasos)
            {
                var desenlace = await PasoAsync(_flujo.Pasos[id], corrida, bloque.Como, items[indice], indice, ct);

                // El ítem salió del bloque (NV-2): lo que le quedaba por hacer no corre.
                if (desenlace.Soltado)
                {
                    soltados++;
                    break;
                }
                if (desenlace.Rechazo is not null || desenlace.Control == PasoResultado.SaltarFase) return desenlace;
            }
        }

        // Soltarlos TODOS no es una confirmación parcial: es una que falló, y se deshace entera. Dejarla
        // completada diría que se entregó algo.
        if (items.Count > 0 && soltados == items.Count)
        {
            return new Desenlace(PasoResultado.Abortar,
                Rejection.Conflict(NadaCumplido, "No se pudo cumplir ninguno de los ítems."), "no se pudo cumplir ningún ítem");
        }

        return Desenlace.Sigue;
    }

    private static IHoldLedger Ledger(Corrida corrida) => (IHoldLedger)corrida.Saga!;

    private static IReadOnlyList<FlowContext> Items(ParaCadaDef bloque, Corrida corrida)
    {
        if (!bloque.Fuente.StartsWith(FlowValidator.Reservas, StringComparison.Ordinal))
        {
            return corrida.Ctx.Get<IReadOnlyList<FlowContext>>(bloque.Fuente);
        }

        return Ledger(corrida).Legs(bloque.Fuente[FlowValidator.Reservas.Length..])
            .Select(l => new FlowContext()
                .Set(HoldLeg.CampoHold, l.HoldId)
                .Set(HoldLeg.CampoCierre, l.CloseTargetId))
            .ToList();
    }

    private async Task<Desenlace> PasoAsync(
        PasoDef definicion, Corrida corrida, string? alias, FlowContext? item, int? indice, CancellationToken ct)
    {
        // Cerrar una reserva única que nunca se hizo no tiene nada que cerrar: es el
        // `if (saga.PaymentId is { } id)` de cada ConfirmAsync. Una compra que se cayó entre apartar
        // y autorizar quedó Running sin cobro, y confirmarla consume el aforo sin capturar nada.
        if (definicion.CierraReserva is { } unica && item is null && Ledger(corrida).Legs(unica).Count == 0)
        {
            return Desenlace.Sigue;
        }

        // Un cobro de cero no es un cobro: el paso no corre, no reserva, y lo que escribiría queda
        // nulo —como al saltar la fase— para que nadie lea un valor que no se produjo.
        if (definicion.OmitirSiCero is { } monto
            && Ambito.Leer<Money?>(monto, corrida.Ctx, alias, item) is { IsZero: true })
        {
            foreach (var nombre in definicion.Escribe) Ambito.Escribir(nombre, null, corrida.Ctx, alias, item);
            return Desenlace.Sigue;
        }

        // Lo que no existe no se deshace ni se devuelve (NN-19): el cobro de una reserva gratis, la garantía que no se
        // pidió. El paso no corre, y lo que escribiría queda nulo, como al omitir un cobro de cero.
        if (definicion.OmitirSiFalta is { } dato && Ambito.Leer<object?>(dato, corrida.Ctx, alias, item) is null)
        {
            foreach (var nombre in definicion.Escribe) Ambito.Escribir(nombre, null, corrida.Ctx, alias, item);
            return Desenlace.Sigue;
        }

        var paso = _pasos.Para(definicion.Tipo)!;
        SalidaDePaso salida;
        try
        {
            salida = await paso.EjecutarAsync(
                new EntradaDePaso(corrida.SagaId, corrida.Origen, definicion, corrida.Ctx, alias, item, indice, _flujo, DuenoDe(corrida)), ct);
        }
        catch (Exception ex) when (definicion.SigueSiFalla && !(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            // Sólo el tipo: el mensaje puede llevar lo que el paso recibió, y lo efímero no se escribe
            // en ningún sitio, tampoco en el log.
            _log.LogWarning("El flujo {Flujo} sigue sin el paso {Paso} en la saga {Saga}: lanzó {Tipo}.",
                _flujo.Clave, definicion.Id, corrida.SagaId, ex.GetType().Name);
            return Desenlace.Sigue;
        }

        if (salida.Rechazo is { } rechazo)
        {
            if (definicion.SigueSiFalla)
            {
                _log.LogWarning("El flujo {Flujo} sigue sin el paso {Paso} en la saga {Saga}: {Codigo}.",
                    _flujo.Clave, definicion.Id, corrida.SagaId, rechazo.Code);
                return Desenlace.Sigue;
            }

            // Transitorio en un paso con llave (001-P10 = A): «no se sabe; pregunta otra vez». No se suelta ni se deshace
            // nada —quizá sí se hizo—: la saga queda viva en esta fase y repetirla con las mismas llaves lo resuelve.
            if (rechazo.IsTransient && paso.Llave != LlaveRequerida.Ninguna && _binding.GuardaLaDuda)
            {
                return new Desenlace(PasoResultado.Abortar, rechazo, definicion.Motivo ?? $"falló el paso «{definicion.Id}»", EnDuda: true);
            }

            // La confirmación parcial (NV-2): la definición declara que este cierre puede soltar su ítem, y el
            // dominio dice si ESTA saga lo admite —en un flujo genérico, la extensión del vertical (NV-13)—. La
            // definición no evalúa nada.
            if (definicion.SueltaSiFalla && item is not null && corrida.Saga is { } enCurso && _binding.SueltaSiFalla(enCurso, corrida.Ctx))
            {
                _log.LogWarning("El flujo {Flujo} suelta un ítem de «{Paso}» en la saga {Saga}: {Codigo}.",
                    _flujo.Clave, definicion.Id, corrida.SagaId, rechazo.Code);
                await SoltarAsync(corrida, definicion, item, ct);
                return Desenlace.SeSolto;
            }

            return new Desenlace(PasoResultado.Abortar, rechazo, definicion.Motivo ?? $"falló el paso «{definicion.Id}»");
        }

        // El paso produce lo que dice producir; la definición nombra los primeros (NB-5: las últimas escrituras
        // opcionales se pueden no nombrar). Que produzca menos de lo que la definición lee, o más de lo que
        // declara, es un defecto del paso.
        if (salida.Valores.Count < definicion.Escribe.Count || salida.Valores.Count > paso.Escrituras)
        {
            throw new InvalidOperationException(
                $"«{definicion.Tipo}» produjo {salida.Valores.Count} valor(es) y declaró {paso.Escrituras}.");
        }
        for (var i = 0; i < definicion.Escribe.Count; i++)
        {
            Ambito.Escribir(definicion.Escribe[i], salida.Valores[i], corrida.Ctx, alias, item);
        }

        if (definicion.Reserva is { } reserva) Reservar(corrida, definicion, reserva, salida, item);
        if (definicion.CierraReserva is { } cerrada)
        {
            CerrarReserva(corrida, cerrada, _flujo.Pasos[cerrada].Reserva!, item, salida.Cerrado, paso.Conserva);
        }

        return new Desenlace(salida.Control, null, null);
    }

    /// <summary>
    /// Suelta el ítem de un cierre que falló (NV-2): deshace en el acto ESA reserva con su <c>antes</c>, le
    /// avisa al enlace, y ejecuta lo nuevo que el enlace arme. Lo que no sale queda pendiente y vivo.
    /// </summary>
    /// <remarks>
    /// <b>Se suelta AQUÍ y no al completar</b>: completar marca hecho lo armado, y dejarlo para entonces
    /// convertiría el apartado de este ítem en cupo retenido que ya no suelta nadie. Si soltar falla, su
    /// compensación queda pendiente (<see cref="Corrida.Vivas"/>) en vez de darse por hecha.
    /// </remarks>
    private async Task SoltarAsync(Corrida corrida, PasoDef definicion, FlowContext item, CancellationToken ct)
    {
        var reservante = definicion.CierraReserva!;
        var reserva = _flujo.Pasos[reservante].Reserva!;
        var soltada = new HoldLeg(item.Get<string>(HoldLeg.CampoHold), item.Get<string>(HoldLeg.CampoCierre));
        var saga = corrida.Saga!;

        if (saga.Compensations.FirstOrDefault(c => c.Kind == reserva.Antes && c.IsPending && c.TargetId == soltada.HoldId) is { } suya)
        {
            saga = await IntentarAsync(corrida, saga, suya, ct);
        }

        var yaEstaban = saga.Compensations.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        saga = _binding.ConItemSoltado(saga, reservante, soltada, corrida.Ctx);
        foreach (var nueva in saga.Compensations.Where(c => !yaEstaban.Contains(c.Id) && c.IsPending).ToList())
        {
            saga = await IntentarAsync(corrida, saga, nueva, ct);
        }

        Guardar(corrida, saga);
    }

    /// <summary>Intenta una compensación ahora; si no sale, queda pendiente y viva.</summary>
    private async Task<TSaga> IntentarAsync(Corrida corrida, TSaga saga, Compensation pendiente, CancellationToken ct)
    {
        var intentada = await _motor.DeshacerUnaAsync(saga, pendiente, ct);
        if (intentada.IsPending) corrida.Vivas.Add(intentada.Id);
        return saga.WithCompensations(saga.Compensations.Select(c => c.Id == pendiente.Id ? intentada : c).ToList());
    }

    /// <summary>Guarda lo reservado en la saga y su compensación ARMADA, en la misma escritura.</summary>
    private void Reservar(Corrida corrida, PasoDef definicion, ReservaDef reserva, SalidaDePaso salida, FlowContext? item)
    {
        var hecho = salida.Reservado
            ?? throw new InvalidOperationException(
                $"El paso «{definicion.Id}» declara una reserva y «{definicion.Tipo}» no dijo qué reservó.");

        // Repetir la fase con las mismas llaves devuelve lo mismo que ya se reservó (001-P10 = A, o una caída a media
        // fase): ya está en la saga con su compensación, y anotarlo otra vez lo desharía dos veces.
        if (Ledger(corrida).Legs(definicion.Id).Any(l => string.Equals(l.HoldId, hecho.Id, StringComparison.Ordinal))) return;

        var saga = _binding.ConReserva(corrida.Saga!, definicion.Id, new HoldLeg(hecho.Id, hecho.CierreId ?? hecho.Id, hecho.Cantidad), item);

        Guardar(corrida, saga.WithCompensations(saga.Compensations
            .Append(Compensation.For(reserva.Antes, hecho.Id, reserva.Motivo ?? $"{_flujo.Clave} no se completó"))
            .ToList()));
    }

    /// <summary>
    /// Le cambia el carácter a la compensación de lo que se acaba de consumir: <c>antes</c> → <c>despues</c>.
    /// </summary>
    /// <remarks>
    /// Cambia la compensación pendiente del kind <c>antes</c> sobre ESA reserva —la única, o la del
    /// ítem del bloque—, y no la de otra reserva que se deshaga igual: anular una autorización ya
    /// capturada no se puede, devolverla sí. La de después apunta a lo que el cierre produjo, o al
    /// objetivo anotado al reservar —el pozo, porque el apartado consumido ya no existe—. Sin
    /// <c>despues</c>, consumir deja la compensación hecha.
    ///
    /// Un cierre que CONSERVA (<see cref="IPaso.Conserva"/>, P7) no la toca: lo conservado no se consumió, así que
    /// deshacer la saga antes de completarla lo sigue anulando, y completar la marca hecha como a todo lo armado.
    /// </remarks>
    private void CerrarReserva(
        Corrida corrida, string reservante, ReservaDef reserva, FlowContext? item, string? objetivo, bool conserva)
    {
        var saga = corrida.Saga!;
        var cerrada = item is not null
            ? new HoldLeg(item.Get<string>(HoldLeg.CampoHold), item.Get<string>(HoldLeg.CampoCierre))
            : Ledger(corrida).Legs(reservante).Single();
        DateTimeOffset? ahora = reserva.Despues is null ? _reloj.GetUtcNow() : null;

        var cambiada = conserva ? saga : saga.WithCompensations(saga.Compensations
            .Select(c => c.Kind == reserva.Antes && c.IsPending && c.TargetId == cerrada.HoldId
                ? reserva.Despues is { } despues
                    ? c with { Kind = despues, TargetId = objetivo ?? cerrada.CloseTargetId }
                    : c with { DoneAtUtc = ahora }
                : c)
            .ToList());

        // Lo que el dominio guarda del cierre va en la MISMA escritura (NV-3): escrito aparte, una caída entre
        // las dos dejaría la compensación apuntando a la reserva sin que la saga sepa de qué apartado salió.
        Guardar(corrida, _binding.ConCierre(cambiada, reservante, cerrada, objetivo));
    }

    /// <summary>
    /// Escribe la saga, con lo que el binding le añada del contexto de este instante
    /// (<see cref="IFlowBinding{TSaga}.AlGuardar"/>): lo que guarda una saga genérica viaja en la MISMA
    /// escritura que la compensación que lo acompaña.
    /// </summary>
    private void Guardar(Corrida corrida, TSaga saga)
    {
        saga = _binding.AlGuardar(saga, corrida.Ctx);
        corrida.Saga = saga;
        corrida.SinGuardar = false;
        _motor.Put(saga);
    }

    private Result<TSaga> Terminar(Corrida corrida, string fase, bool ultima)
    {
        var saga = corrida.Saga!;

        // La fase en duda salió entera: ya no hay duda que anotar (001-P10 = A).
        if (_binding.FaseEnDuda(saga) is not null)
        {
            saga = _binding.ConFaseEnDuda(saga, null);
            corrida.Saga = saga;
            corrida.SinGuardar = true;
        }
        if (!ultima)
        {
            // Una fase que siguió escribiendo después de su última reserva deja en el contexto algo que
            // una saga genérica guarda: se escribe si el binding cambió la saga. Una tipada devuelve la
            // MISMA instancia, y no hay escritura de más.
            if (corrida.SinGuardar || !ReferenceEquals(_binding.AlGuardar(saga, corrida.Ctx), saga)) Guardar(corrida, saga);
            return Result.Ok(corrida.Saga!);
        }

        // Completar es la escritura que no se puede deshacer, y se hace contra el DISCO, no contra la
        // copia de esta corrida: si el turno venció mientras un paso tardaba más que el arriendo y
        // otro deshizo la saga, escribir Completed encima dejaría entradas emitibles sobre un cobro
        // devuelto. Lo que otro decidió gana, y se grita.
        if (_motor.Find(corrida.SagaId) is { Status: not SagaStatus.Running } enDisco)
        {
            _log.LogError(
                "El flujo {Flujo} terminó «{Fase}» sobre la saga {Saga} y la encontró {Estado}: no se completa. Su turno venció antes de terminar.",
                _flujo.Clave, fase, corrida.SagaId, enDisco.Status);
            return Result.Rejected<TSaga>(Rejection.Conflict(NoEnCurso,
                $"La fase «{fase}» terminó sobre {corrida.SagaId} y la saga ya está {enDisco.Status}."));
        }

        // Salió: ya no hay nada que deshacer. Lo armado se marca hecho para que el barrido no lo
        // intente — armada no es pendiente, pero una saga completada tampoco tiene nada armado.
        //
        // Con UNA excepción (#40, NV-2): la compensación de un ítem soltado que no salió sigue siendo trabajo
        // de verdad. Marcarla hecha porque «la saga salió» perdería ese cupo en silencio. Es lo mismo que hace
        // TripFlow, con su misma limitación: hoy el barrido sólo recoge sagas que se están deshaciendo
        // (IsUnwinding), así que nadie reintenta una viva sobre una saga completada.
        var ahora = _reloj.GetUtcNow();
        Guardar(corrida, _binding.ConError(saga
            .WithStatus(SagaStatus.Completed)
            .WithCompensations(saga.Compensations
                .Select(c => c.IsPending && !corrida.Vivas.Contains(c.Id) ? c with { DoneAtUtc = ahora } : c)
                .ToList()),
            null));
        return Result.Ok(corrida.Saga!);
    }

    /// <summary>Anota el fallo, deshace lo que ya se hizo y devuelve el rechazo original.</summary>
    /// <remarks>
    /// Antes de nacer la saga no hay nada que deshacer: el rechazo vuelve tal cual y no se escribe
    /// nada. Es la diferencia entre la tarjeta rechazada —tres butacas que soltar— y el precio que no
    /// se pudo cotizar, que no tocó el aforo de nadie.
    /// </remarks>
    /// <summary>
    /// Deja la saga viva y EN DUDA en <paramref name="fase"/> (001-P10 = A): un paso con llave dio un rechazo transitorio,
    /// y no se sabe si se hizo. No se deshace nada; se anota el fallo y la fase, y vuelve el rechazo transitorio.
    /// </summary>
    /// <remarks>
    /// <para><b>Quién la termina.</b> Quien repite la fase con la misma llave: las llaves de cada paso derivan de la saga, y
    /// la capacidad contesta lo que ya hizo (el cobro en duda de #183 pregunta antes de autorizar otra vez). O quien la
    /// cancela. Si nadie vuelve, el barrido la deshace pasado el plazo de abandono, como a cualquier saga viva.</para>
    ///
    /// <para><b>Sólo con llave.</b> Un paso sin llave que se repite no se sabe si duplica: ése sigue deshaciendo, como uno
    /// que rechaza de verdad.</para>
    /// </remarks>
    private Result<TSaga> DejarEnDuda(Corrida corrida, string fase, Rejection rechazo)
    {
        var saga = corrida.Saga!;
        _log.LogWarning("El flujo {Flujo} deja la saga {Saga} en duda en «{Fase}»: {Error}", _flujo.Clave, saga.Id, fase, rechazo);
        Guardar(corrida, _binding.ConFaseEnDuda(_binding.ConError(saga, rechazo.ToString()), fase));
        return Result.Rejected<TSaga>(rechazo);
    }

    private async Task<Result<TSaga>> FallarAsync(Corrida corrida, Rejection rechazo, string motivo, CancellationToken ct)
    {
        if (corrida.Saga is not { } saga) return Result.Rejected<TSaga>(rechazo);

        _log.LogWarning("El flujo {Flujo} deshace la saga {Saga} ({Motivo}): {Error}", _flujo.Clave, saga.Id, motivo, rechazo);
        _motor.Put(_binding.AlGuardar(_binding.ConError(saga, rechazo.ToString()), corrida.Ctx));

        // Con el turno que ya tiene esta fase: el arriendo no es reentrante, y pedirlo otra vez
        // dejaría la compensación en línea esperándose a sí misma hasta que la hiciera el barrido.
        await _motor.CompensarConTurnoAsync(saga.Id, motivo, ct);
        return Result.Rejected<TSaga>(rechazo);
    }
}
