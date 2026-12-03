using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Web.Services;

/// <summary>El copy es-CO de un hecho transaccional. Un registro por <see cref="NotificationTypes"/>.</summary>
public sealed record TransactionalCopy(
    string Subject,
    string Heading,
    string Intro,
    string CodeLabel,
    string? ActionLabel);

/// <summary>
/// El copy de los emails transaccionales, data-driven: UN mapa <c>Type → copy</c> que
/// alimenta UNA sola plantilla (<c>Views/Emails/Transactional.cshtml</c>). Es lo que evita
/// una plantilla por dominio — la duplicación que la regla de oro del doc 25 prohíbe.
/// </summary>
/// <remarks>
/// Un <c>Type</c> sin copy NO revienta ni queda mudo: cae al <see cref="Fallback"/>
/// genérico y el canal loguea un warning. Así un vertical nuevo notifica desde el día 1 y
/// el copy fino llega después.
///
/// <para>Un mismo hecho puede necesitar dos textos (<see cref="NotificationEvent.Variant"/>): las
/// entradas confirmadas no se le cuentan igual a quien va que a quien las compró para otros. La
/// variante se busca primero y, si no tiene copy, cae al de su tipo — nunca al genérico.</para>
/// </remarks>
public static class TransactionalEmailCopy
{
    /// <summary>Copy genérico para un Type sin entrada — nunca un hueco silencioso.</summary>
    public static readonly TransactionalCopy Fallback = new(
        Subject: "Confirmación",
        Heading: "Tenemos una confirmación para ti",
        Intro: "Registramos la siguiente operación en tu cuenta. Guarda este código como comprobante.",
        CodeLabel: "Código",
        ActionLabel: "Ver detalle");

    private static readonly IReadOnlyDictionary<string, TransactionalCopy> _map =
        new Dictionary<string, TransactionalCopy>(StringComparer.OrdinalIgnoreCase)
        {
            [NotificationTypes.ShopOrderPaid] = new(
                Subject: "Tu compra está confirmada",
                Heading: "¡Gracias por tu compra!",
                Intro: "Recibimos tu pago y tu pedido quedó confirmado. Te avisaremos cuando lo despachemos.",
                CodeLabel: "Número de pedido",
                ActionLabel: "Ver mi pedido"),

            [NotificationTypes.TravelOrderConfirmed] = new(
                Subject: "Tu viaje está confirmado",
                Heading: "¡Tu viaje está listo!",
                Intro: "Confirmamos tu pago y tus reservas. Presenta este código al momento del check-in.",
                CodeLabel: "Código de reserva",
                ActionLabel: "Ver mi viaje"),

            [NotificationTypes.HotelReservationConfirmed] = new(
                Subject: "Tu reserva está confirmada",
                Heading: "¡Te esperamos!",
                Intro: "Recibimos tu pago y tu reserva quedó confirmada. En «Mi reserva» la ves cuando quieras y, si tu tarifa lo permite, la cancelas.",
                CodeLabel: "Número de reserva",
                ActionLabel: "Ver mi reserva"),

            [NotificationTypes.HotelReservationCancelled] = new(
                Subject: "Tu reserva quedó cancelada",
                Heading: "Cancelamos tu reserva",
                Intro: "Tu reserva quedó cancelada y la habitación vuelve a estar disponible. Abajo está lo que te devolvemos según tu tarifa.",
                CodeLabel: "Número de reserva",
                ActionLabel: "Ver mi reserva"),

            [NotificationTypes.EventTicketsConfirmed] = new(
                Subject: "Tus entradas están listas",
                Heading: "¡Nos vemos en el evento!",
                Intro: "Tu compra quedó confirmada. Estas son tus entradas — llévalas contigo el día del evento.",
                CodeLabel: "Número de orden",
                ActionLabel: "Ver mis entradas"),

            [NotificationTypes.EnrollmentActive] = new(
                Subject: "Tu matrícula está activa",
                Heading: "¡Bienvenido al curso!",
                Intro: "Tu matrícula quedó activa. Ya puedes empezar cuando quieras — tu progreso se guarda solo.",
                CodeLabel: "Matrícula",
                ActionLabel: "Ir al curso"),

            [NotificationTypes.GovCaseFiled] = new(
                Subject: "Radicamos tu trámite",
                Heading: "Tu trámite quedó radicado",
                Intro: "Recibimos tu solicitud. Guarda el número de radicado: es tu comprobante y con él puedes consultar el estado.",
                CodeLabel: "Radicado",
                ActionLabel: "Consultar mi trámite"),

            [NotificationTypes.GovCaseDecided] = new(
                Subject: "Tu trámite tiene una decisión",
                Heading: "Actualizamos tu trámite",
                Intro: "Tu solicitud fue revisada y tiene una decisión. Consulta el detalle con tu número de radicado.",
                CodeLabel: "Radicado",
                ActionLabel: "Ver la decisión"),

            // Salud (003-salud-cita, I8 P18): sin el dato clínico —ni el examen, ni el medicamento, ni el mensaje—, que se
            // lee en el portal con la sesión del paciente. El código es la fecha del aviso.
            [NotificationTypes.SaludResultadoLiberado] = new(
                Subject: "Tienes un resultado nuevo",
                Heading: "Tu consultorio liberó un resultado",
                Intro: "El médico revisó un resultado de tus exámenes y ya lo puedes ver en tu portal, con su rango de referencia.",
                CodeLabel: "Fecha",
                ActionLabel: "Ver mis resultados"),

            [NotificationTypes.SaludRenovacionRespondida] = new(
                Subject: "Respondieron tu pedido de renovación",
                Heading: "Tu consultorio respondió tu renovación",
                Intro: "El médico revisó la renovación de receta que pediste. En tu portal ves si salió una receta nueva.",
                CodeLabel: "Fecha",
                ActionLabel: "Ver mis medicamentos"),

            [NotificationTypes.SaludMensajeRespondido] = new(
                Subject: "Tu consultorio te respondió",
                Heading: "Tienes una respuesta nueva",
                Intro: "El consultorio contestó tu mensaje. Lo puedes leer en tu portal.",
                CodeLabel: "Fecha",
                ActionLabel: "Ver mis mensajes"),
        };

    /// <summary>Copy por variante de un hecho, con la clave <c>{Type}|{Variant}</c>.</summary>
    private static readonly IReadOnlyDictionary<string, TransactionalCopy> _variants =
        new Dictionary<string, TransactionalCopy>(StringComparer.OrdinalIgnoreCase)
        {
            [Clave(NotificationTypes.EventTicketsConfirmed, NotificationVariants.EventBuyerNotAttending)] = new(
                Subject: "Las entradas que compraste están listas",
                Heading: "¡Tu compra está confirmada!",
                Intro: "Estas son las entradas que compraste. Compártelas con las personas que van a asistir: cada una necesita la suya para entrar el día del evento.",
                CodeLabel: "Número de orden",
                ActionLabel: "Ver las entradas"),

            [Clave(NotificationTypes.GovCaseDecided, NotificationVariants.GovCaseInReview)] = new(
                Subject: "Tu trámite está en revisión",
                Heading: "Estamos revisando tu trámite",
                Intro: "Tu solicitud está en revisión. Te avisaremos cuando haya una decisión; con tu número de radicado puedes consultar el estado.",
                CodeLabel: "Radicado",
                ActionLabel: "Consultar mi trámite"),
        };

    private static string Clave(string type, string variant) => $"{type}|{variant}";

    /// <summary>
    /// Copy de la variante del tipo; sin variante o sin copy para ella, el del tipo.
    /// </summary>
    public static TransactionalCopy For(string type, string? variant, out bool isFallback)
    {
        if (!string.IsNullOrWhiteSpace(type)
            && !string.IsNullOrWhiteSpace(variant)
            && _variants.TryGetValue(Clave(type, variant), out var copy))
        {
            isFallback = false;
            return copy;
        }
        return For(type, out isFallback);
    }

    /// <summary>Copy del tipo, o <see cref="Fallback"/> si no hay. <paramref name="isFallback"/> avisa al canal para loguear.</summary>
    public static TransactionalCopy For(string type, out bool isFallback)
    {
        if (!string.IsNullOrWhiteSpace(type) && _map.TryGetValue(type, out var copy))
        {
            isFallback = false;
            return copy;
        }
        isFallback = true;
        return Fallback;
    }
}
