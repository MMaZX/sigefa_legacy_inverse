using System.Collections.Generic;
using SIGEFA.Administradores.TransferenciaAtencion;

namespace SIGEFA.Administradores.ReqVenta;

// Catálogo de pasos en español claro para el diálogo de progreso.
// Cada método devuelve la lista ordenada, con todos los pasos en Pendiente
// y en una lista nueva por llamada para que el llamador no altere el catálogo.
public static class ReqVentaTextos
{
    // Claves estables de paso; T2 las repite al emitir el progreso.
    public const string ComprobarRequerimiento = "ComprobarRequerimiento";
    public const string RevisarStock = "RevisarStock";
    public const string CrearExtorno = "CrearExtorno";
    public const string RegistrarSalida = "RegistrarSalida";
    public const string RegistrarIngreso = "RegistrarIngreso";
    public const string AprobarExtorno = "AprobarExtorno";
    public const string MarcarAnulado = "MarcarAnulado";
    public const string RechazarTransferencias = "RechazarTransferencias";
    public const string DevolverReservas = "DevolverReservas";

    public const string Verificar = TransferenciaAtencionTextos.Verificar;
    public const string Confirmar = TransferenciaAtencionTextos.Confirmar;

    // Pasos de la anulación directa de un pendiente, en orden. Con datos, una línea por reserva liberada.
    public static IReadOnlyList<PasoOperacion> PasosAnulacionPendiente(ReqVentaAnulacionDatos datos = null)
    {
        var pasos = new List<PasoOperacion>
        {
            Nuevo(ComprobarRequerimiento, "¿Se puede anular el requerimiento?"),
            Nuevo(RechazarTransferencias, "Rechazar las transferencias pendientes"),
            Nuevo(DevolverReservas, "Liberar el stock reservado"),
        };
        AgregarProductos(pasos, datos?.Reserva, TransferenciaAtencionTextos.FlechaIngreso, TransferenciaAtencionTextos.ClaveIngresoProducto);
        AgregarCierre(pasos);
        return pasos;
    }

    // Pasos de la anulación con extorno, en orden. Con datos, una línea por producto que sale y que ingresa.
    public static IReadOnlyList<PasoOperacion> PasosAnulacionConExtorno(ReqVentaAnulacionDatos datos = null)
    {
        var pasos = new List<PasoOperacion>
        {
            Nuevo(ComprobarRequerimiento, "¿Se puede anular el requerimiento?"),
            Nuevo(RevisarStock, "¿Hay stock para devolver?"),
            Nuevo(CrearExtorno, "Crear la devolución"),
            Nuevo(RegistrarSalida, "Salida " + Almacen("de ", datos?.NombreAlmacenSolicitante, "del almacén solicitante")),
        };
        AgregarProductos(pasos, datos?.Devolucion, TransferenciaAtencionTextos.FlechaSalida, TransferenciaAtencionTextos.ClaveSalidaProducto);
        pasos.Add(Nuevo(RegistrarIngreso, "Ingreso " + Almacen("a ", datos?.NombreAlmacenDespacho, "al almacén de despacho")));
        AgregarProductos(pasos, datos?.Devolucion, TransferenciaAtencionTextos.FlechaIngreso, TransferenciaAtencionTextos.ClaveIngresoProducto);
        pasos.Add(Nuevo(AprobarExtorno, "Aceptar la devolución"));
        AgregarCierre(pasos);
        return pasos;
    }

    private static void AgregarCierre(List<PasoOperacion> pasos)
    {
        pasos.Add(Nuevo(MarcarAnulado, "Anular el requerimiento"));
        pasos.Add(Nuevo(Verificar, "Revisar que todo quedó bien"));
        pasos.Add(Nuevo(Confirmar, "Guardar todo"));
    }

    private static PasoOperacion Nuevo(string clave, string texto)
    {
        return new PasoOperacion(clave, texto, EstadoPaso.Pendiente);
    }

    private static string Almacen(string preposicion, string nombre, string porDefecto)
    {
        return string.IsNullOrWhiteSpace(nombre) ? porDefecto : preposicion + nombre.Trim();
    }

    private static void AgregarProductos(List<PasoOperacion> pasos, List<LineaTransferencia> lineas, string flecha, System.Func<int, string> clave)
    {
        if (lineas == null)
        {
            return;
        }

        for (int i = 0; i < lineas.Count; i++)
        {
            pasos.Add(Nuevo(clave(i), TransferenciaAtencionTextos.TextoProducto(flecha, lineas[i])));
        }
    }

    // Claves de los pasos de la aprobación (T5b-2). Distintas de las de anulación para no chocar en Paso().
    public const string ComprobarDatosAprobacion = "ComprobarDatosAprobacion";
    public const string AprobarRequerimiento = "AprobarRequerimiento";
    public const string SepararStock = "SepararStock";
    public const string CrearTransferencia = "CrearTransferencia";
    public const string RegistrarSalidaDespacho = "RegistrarSalidaDespacho";
    public const string RegistrarIngresoSolicitante = "RegistrarIngresoSolicitante";
    public const string AprobarTransferencia = "AprobarTransferencia";
    public const string ActualizarRequerimiento = "ActualizarRequerimiento";

    // Pasos de la aprobación de un requerimiento de venta, en orden. Con productos (código de línea y línea de la
    // grilla), una línea por producto en la salida y en el ingreso.
    public static IReadOnlyList<PasoOperacion> PasosAprobacion(
        string almacenDespacho = null,
        string almacenSolicitante = null,
        IList<KeyValuePair<int, LineaTransferencia>> productos = null)
    {
        var pasos = new List<PasoOperacion>
        {
            Nuevo(ComprobarDatosAprobacion, "¿Se puede aprobar el requerimiento?"),
            Nuevo(AprobarRequerimiento, "Aprobar el requerimiento"),
            Nuevo(SepararStock, "Reservar el stock"),
            Nuevo(CrearTransferencia, "Crear la transferencia"),
            Nuevo(RegistrarSalidaDespacho, "Salida " + Almacen("de ", almacenDespacho, "del almacén de despacho")),
        };
        AgregarProductos(pasos, productos, TransferenciaAtencionTextos.FlechaSalida, TransferenciaAtencionTextos.ClaveSalidaProducto);
        pasos.Add(Nuevo(RegistrarIngresoSolicitante, "Ingreso " + Almacen("a ", almacenSolicitante, "al almacén solicitante")));
        AgregarProductos(pasos, productos, TransferenciaAtencionTextos.FlechaIngreso, TransferenciaAtencionTextos.ClaveIngresoProducto);
        pasos.Add(Nuevo(AprobarTransferencia, "Aceptar la transferencia"));
        pasos.Add(Nuevo(ActualizarRequerimiento, "Actualizar el requerimiento"));
        pasos.Add(Nuevo(Verificar, "Revisar que todo quedó bien"));
        pasos.Add(Nuevo(Confirmar, "Guardar todo"));
        return pasos;
    }

    private static void AgregarProductos(
        List<PasoOperacion> pasos, IList<KeyValuePair<int, LineaTransferencia>> productos, string flecha, System.Func<int, string> clave)
    {
        if (productos == null)
        {
            return;
        }

        foreach (KeyValuePair<int, LineaTransferencia> producto in productos)
        {
            pasos.Add(Nuevo(clave(producto.Key), TransferenciaAtencionTextos.TextoProducto(flecha, producto.Value)));
        }
    }

    // Arma el paso para informar el progreso con el texto del catálogo por clave.
    // Si la clave no está en el catálogo, usa la clave como texto para no perderla.
    public static PasoOperacion Paso(string clave, EstadoPaso estado, string detalle = null)
    {
        foreach (PasoOperacion paso in PasosAnulacionConExtorno())
        {
            if (paso.Clave == clave)
            {
                return new PasoOperacion(clave, paso.Texto, estado, detalle);
            }
        }

        foreach (PasoOperacion paso in PasosAnulacionPendiente())
        {
            if (paso.Clave == clave)
            {
                return new PasoOperacion(clave, paso.Texto, estado, detalle);
            }
        }

        foreach (PasoOperacion paso in PasosAprobacion())
        {
            if (paso.Clave == clave)
            {
                return new PasoOperacion(clave, paso.Texto, estado, detalle);
            }
        }

        return new PasoOperacion(clave, clave, estado, detalle);
    }
}
