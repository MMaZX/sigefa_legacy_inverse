using System.Collections.Generic;
using SIGEFA.Administradores.ReqVenta;

namespace SIGEFA.Administradores.TransferenciaAtencion;

// Catálogo de pasos en español claro para el diálogo de progreso de aceptar y rechazar transferencias.
// Cada método devuelve una lista nueva con todos los pasos en Pendiente.
public static class TransferenciaAtencionTextos
{
    public const string Comprobar = "ComprobarTransferencia";
    public const string RegistrarSalida = "RegistrarSalidaOrigen";
    public const string RegistrarIngreso = "RegistrarIngresoDestino";
    public const string Aprobar = "AprobarTransferencia";
    public const string RegistrarRechazo = "RegistrarRechazo";
    public const string ActualizarRequerimiento = "ActualizarRequerimiento";
    public const string Confirmar = "ConfirmarCambios";

    public static IReadOnlyList<PasoOperacion> PasosAceptacion()
    {
        return new List<PasoOperacion>
        {
            new PasoOperacion(Comprobar, "Comprobar que la transferencia siga pendiente", EstadoPaso.Pendiente),
            new PasoOperacion(RegistrarSalida, "Registrar la nota de salida del almacén de origen", EstadoPaso.Pendiente),
            new PasoOperacion(RegistrarIngreso, "Registrar la nota de ingreso del almacén de destino", EstadoPaso.Pendiente),
            new PasoOperacion(Aprobar, "Aprobar la transferencia y registrar quién la atendió", EstadoPaso.Pendiente),
            new PasoOperacion(ActualizarRequerimiento, "Actualizar el requerimiento de almacén", EstadoPaso.Pendiente),
            new PasoOperacion(Confirmar, "Confirmar todo junto en la base de datos", EstadoPaso.Pendiente),
        };
    }

    public static IReadOnlyList<PasoOperacion> PasosRechazo()
    {
        return new List<PasoOperacion>
        {
            new PasoOperacion(Comprobar, "Comprobar que la transferencia siga pendiente", EstadoPaso.Pendiente),
            new PasoOperacion(RegistrarRechazo, "Marcar la transferencia como rechazada y registrar quién la atendió", EstadoPaso.Pendiente),
            new PasoOperacion(ActualizarRequerimiento, "Actualizar el requerimiento de almacén", EstadoPaso.Pendiente),
            new PasoOperacion(Confirmar, "Confirmar todo junto en la base de datos", EstadoPaso.Pendiente),
        };
    }
}
