using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Web.Services;

/// <summary>
/// La llave de «Mi reserva» con su secreto bajo custodia (D-006-H2): el configurado en
/// <c>Synergos:Viajes:Reserva:SigningSecret</c>, o uno generado una vez y guardado cifrado en el llavero de
/// DataProtection, igual que el del QR de las entradas (<see cref="TicketSigningKeyProvider"/>). Perezosa: el secreto se
/// resuelve la primera vez que se firma o se abre una llave, no al arrancar.
/// </summary>
public sealed class LlaveDeLaReservaCustodiada : ILlaveDeLaReserva, IDisposable
{
    private readonly CustodiaDeLlaveDeFirma _custodia;
    private readonly Lazy<ILlaveDeLaReserva> _llave;

    public LlaveDeLaReservaCustodiada(
        IJsonEntityStore store,
        IDataProtectionProvider dataProtectionProvider,
        IOptions<ReservaSettings> options,
        ILogger<LlaveDeLaReservaCustodiada> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _custodia = new CustodiaDeLlaveDeFirma(
            store,
            dataProtectionProvider,
            keyId: "reserva-llave-v1",
            protectorPurpose: "Synergos.Reservas.Llave.v1",
            secretoConfigurado: () => options.Value.SigningSecret,
            sujeto: "Reservas",
            claveDeConfiguracion: ReservaSettings.Seccion + ":SigningSecret",
            consecuenciaDePerderla: "los enlaces de «Mi reserva» ya enviados dejarán de abrir la reserva",
            logger: logger);
        _llave = new Lazy<ILlaveDeLaReserva>(
            () => new HmacLlaveDeLaReserva(_custodia.GetKeyAsync().GetAwaiter().GetResult()),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public string Firmar(string reservationId) => _llave.Value.Firmar(reservationId);

    public string? Abrir(string? llave) => _llave.Value.Abrir(llave);

    public void Dispose() => _custodia.Dispose();
}
