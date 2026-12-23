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

    internal const string FlechaSalida = "↓";
    internal const string FlechaIngreso = "↑";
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
            new PasoOperacion(Comprobar, "¿Sigue pendiente la transferencia?", EstadoPaso.Pendiente),
            new PasoOperacion(RegistrarSalida, "Salida de " + Nombre(datos == null ? null : datos.NombreAlmacenOrigen, "el almacén de origen"), EstadoPaso.Pendiente),
        };
        AgregarProductos(pasos, datos, FlechaSalida, ClaveSalidaProducto);
        pasos.Add(new PasoOperacion(RegistrarIngreso, "Ingreso a " + Nombre(datos == null ? null : datos.NombreAlmacenDestino, "el almacén de destino"), EstadoPaso.Pendiente));
        AgregarProductos(pasos, datos, FlechaIngreso, ClaveIngresoProducto);
        pasos.Add(new PasoOperacion(Aprobar, "Marcar la transferencia como aceptada", EstadoPaso.Pendiente));
        pasos.Add(new PasoOperacion(ActualizarRequerimiento, "Actualizar el requerimiento", EstadoPaso.Pendiente));
        pasos.Add(new PasoOperacion(Verificar, "Revisar que todo quedó bien", EstadoPaso.Pendiente));
        pasos.Add(new PasoOperacion(Confirmar, "Guardar todo", EstadoPaso.Pendiente));
        return pasos;
    }

    public static IReadOnlyList<PasoOperacion> PasosRechazo()
    {
        return new List<PasoOperacion>
        {
            new PasoOperacion(Comprobar, "¿Sigue pendiente la transferencia?", EstadoPaso.Pendiente),
            new PasoOperacion(RegistrarRechazo, "Marcar la transferencia como rechazada", EstadoPaso.Pendiente),
            new PasoOperacion(ActualizarRequerimiento, "Actualizar el requerimiento", EstadoPaso.Pendiente),
            new PasoOperacion(Verificar, "Revisar que todo quedó bien", EstadoPaso.Pendiente),
            new PasoOperacion(Confirmar, "Guardar todo", EstadoPaso.Pendiente),
        };
    }

    // Pasos de "Generar TD" desde un requerimiento: una línea por producto que viaja en la transferencia.
    public const string PrepararGeneracion = "PrepararGeneracion";
    public const string CrearTransferencia = "CrearTransferencia";
    private const string FlechaTransferencia = "→";

    public static string ClaveProductoTransferencia(int indice)
    {
        return "ProductoTransferencia:" + indice;
    }

    public static IReadOnlyList<PasoOperacion> PasosGeneracion(DatosGeneracionTransferencia datos)
    {
        var pasos = new List<PasoOperacion>
        {
            new PasoOperacion(Comprobar, "¿El requerimiento sigue disponible?", EstadoPaso.Pendiente),
            new PasoOperacion(PrepararGeneracion, "Tomar el número de la transferencia", EstadoPaso.Pendiente),
            new PasoOperacion(CrearTransferencia, "Crear la transferencia", EstadoPaso.Pendiente),
        };
        if (datos != null)
        {
            for (int i = 0; i < datos.Lineas.Count; i++)
            {
                pasos.Add(new PasoOperacion(ClaveProductoTransferencia(i), TextoProducto(FlechaTransferencia, datos.Lineas[i]), EstadoPaso.Pendiente));
            }
        }

        pasos.Add(new PasoOperacion(ActualizarRequerimiento, "Actualizar el requerimiento", EstadoPaso.Pendiente));
        pasos.Add(new PasoOperacion(Verificar, "Revisar que todo quedó bien", EstadoPaso.Pendiente));
        pasos.Add(new PasoOperacion(Confirmar, "Guardar todo", EstadoPaso.Pendiente));
        return pasos;
    }

    // Texto de la línea de un producto: flecha, cantidad con su unidad y nombre del producto.
    public static string TextoProducto(string flecha, LineaTransferencia linea)
    {
        string cantidad = linea.Cantidad.ToString("0.####");
        string unidad = string.IsNullOrWhiteSpace(linea.Unidad) ? string.Empty : " " + linea.Unidad.Trim();
        string nombre = string.IsNullOrWhiteSpace(linea.Descripcion) ? "producto " + linea.CodProducto : linea.Descripcion.Trim();
        return Sangria + flecha + "  " + cantidad + unidad + "  " + nombre;
    }

    public static string TextoProducto(string flecha, LineaGeneracion linea)
    {
        return TextoProducto(flecha, new LineaTransferencia
        {
            CodProducto = linea.CodProducto,
            Descripcion = linea.Descripcion,
            Unidad = linea.Unidad,
            Cantidad = linea.Cantidad,
        });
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
