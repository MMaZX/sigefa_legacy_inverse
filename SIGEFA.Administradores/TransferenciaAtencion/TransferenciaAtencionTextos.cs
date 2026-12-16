using System.Collections.Generic;
using SIGEFA.Administradores.ReqVenta;

namespace SIGEFA.Administradores.TransferenciaAtencion;

// Catálogo de pasos en español claro para el diálogo de progreso de aceptar y rechazar transferencias.
// Cada método devuelve una lista nueva con todos los pasos en Pendiente. Al aceptar, la salida y el ingreso
// llevan una línea por producto (con flecha hacia abajo en la salida y hacia arriba en el ingreso).
public static class TransferenciaAtencionTextos
{
    public const string Comprobar = "ComprobarTransferencia";
    public const string RegistrarSalida = "RegistrarSalidaOrigen";
    public const string RegistrarIngreso = "RegistrarIngresoDestino";
    public const string Aprobar = "AprobarTransferencia";
    public const string RegistrarRechazo = "RegistrarRechazo";
    public const string ActualizarRequerimiento = "ActualizarRequerimiento";
    public const string Verificar = "VerificarRegistro";
    public const string Confirmar = "ConfirmarCambios";

    private const string FlechaSalida = "↓";
    private const string FlechaIngreso = "↑";
    private const string Sangria = "        ";

    // Clave del paso de un producto dentro de la salida (indice base cero de la línea).
    public static string ClaveSalidaProducto(int indice)
    {
        return "SalidaProducto:" + indice;
    }

    // Clave del paso de un producto dentro del ingreso (indice base cero de la línea).
    public static string ClaveIngresoProducto(int indice)
    {
        return "IngresoProducto:" + indice;
    }

    public static IReadOnlyList<PasoOperacion> PasosAceptacion(DatosAceptacionTransferencia datos)
    {
        var pasos = new List<PasoOperacion>
        {
            new PasoOperacion(Comprobar, "¿La transferencia sigue pendiente?", EstadoPaso.Pendiente),
            new PasoOperacion(RegistrarSalida, "Salida de " + Nombre(datos == null ? null : datos.NombreAlmacenOrigen, "el almacén de origen"), EstadoPaso.Pendiente),
        };
        AgregarProductos(pasos, datos, FlechaSalida, ClaveSalidaProducto);
        pasos.Add(new PasoOperacion(RegistrarIngreso, "Ingreso a " + Nombre(datos == null ? null : datos.NombreAlmacenDestino, "el almacén de destino"), EstadoPaso.Pendiente));
        AgregarProductos(pasos, datos, FlechaIngreso, ClaveIngresoProducto);
        pasos.Add(new PasoOperacion(Aprobar, "Actualizar los datos de la transferencia", EstadoPaso.Pendiente));
        pasos.Add(new PasoOperacion(ActualizarRequerimiento, "Actualizar el estado del requerimiento de almacén", EstadoPaso.Pendiente));
        pasos.Add(new PasoOperacion(Verificar, "Verificar que quedó 1 salida y 1 ingreso con todos los productos", EstadoPaso.Pendiente));
        pasos.Add(new PasoOperacion(Confirmar, "Guardar todo junto en la base de datos", EstadoPaso.Pendiente));
        return pasos;
    }

    public static IReadOnlyList<PasoOperacion> PasosRechazo()
    {
        return new List<PasoOperacion>
        {
            new PasoOperacion(Comprobar, "¿La transferencia sigue pendiente?", EstadoPaso.Pendiente),
            new PasoOperacion(RegistrarRechazo, "Marcar la transferencia como rechazada", EstadoPaso.Pendiente),
            new PasoOperacion(ActualizarRequerimiento, "Actualizar el estado del requerimiento de almacén", EstadoPaso.Pendiente),
            new PasoOperacion(Confirmar, "Guardar todo junto en la base de datos", EstadoPaso.Pendiente),
        };
    }

    // Texto de la línea de un producto: flecha, cantidad con su unidad y nombre del producto.
    public static string TextoProducto(string flecha, LineaTransferencia linea)
    {
        string cantidad = linea.Cantidad.ToString("0.####");
        string unidad = string.IsNullOrWhiteSpace(linea.Unidad) ? string.Empty : " " + linea.Unidad.Trim();
        string nombre = string.IsNullOrWhiteSpace(linea.Descripcion) ? "producto " + linea.CodProducto : linea.Descripcion.Trim();
        return Sangria + flecha + "  " + cantidad + unidad + "  " + nombre;
    }

    private static void AgregarProductos(
        List<PasoOperacion> pasos, DatosAceptacionTransferencia datos, string flecha, System.Func<int, string> clave)
    {
        if (datos == null)
        {
            return;
        }

        for (int i = 0; i < datos.Lineas.Count; i++)
        {
            pasos.Add(new PasoOperacion(clave(i), TextoProducto(flecha, datos.Lineas[i]), EstadoPaso.Pendiente));
        }
    }

    private static string Nombre(string nombre, string porDefecto)
    {
        return string.IsNullOrWhiteSpace(nombre) ? porDefecto : nombre.Trim();
    }
}
