using System.Collections.Generic;
using SIGEFA.Administradores.ReqVenta;
using SIGEFA.Administradores.TransferenciaAtencion;

namespace SIGEFA.Administradores.AnulacionVenta;

// Catálogo de pasos en español claro. Los pasos que no aplican no aparecen.
public static class AnulacionVentaTextos
{
    public const string Comprobar = "AnulacionVentaComprobar";
    public const string Anular = "AnulacionVentaAnular";
    public const string Pagos = "AnulacionVentaPagos";
    public const string Devolver = "AnulacionVentaDevolver";
    public const string Despacho = "AnulacionVentaDespacho";
    public const string Verificar = "AnulacionVentaVerificar";
    public const string Confirmar = "AnulacionVentaConfirmar";

    public static string ClaveProducto(int indice)
    {
        return "AnulacionVentaProducto:" + indice;
    }

    public static IReadOnlyList<PasoOperacion> Pasos(AnulacionVentaDatos datos)
    {
        var pasos = new List<PasoOperacion>
        {
            Nuevo(Comprobar, "¿Se puede anular la venta?"),
            Nuevo(Anular, "Anular la venta"),
        };
        if (datos.TienePagos)
        {
            pasos.Add(Nuevo(Pagos, "Anular los pagos"));
        }

        string almacen = string.IsNullOrWhiteSpace(datos.NombreAlmacen) ? "al almacén" : "a " + datos.NombreAlmacen.Trim();
        pasos.Add(Nuevo(Devolver, "Devolver los productos " + almacen));
        for (int i = 0; i < datos.Productos.Count; i++)
        {
            pasos.Add(Nuevo(ClaveProducto(i), TransferenciaAtencionTextos.TextoProducto(TransferenciaAtencionTextos.FlechaIngreso, datos.Productos[i])));
        }

        if (datos.TieneDespacho)
        {
            pasos.Add(Nuevo(Despacho, "Anular el despacho"));
        }

        if (datos.CodRequerimiento > 0)
        {
            foreach (PasoOperacion paso in ReqVentaTextos.PasosAnulacionConExtorno(datos.Devolucion))
            {
                // La revisión y el guardado final son los de la venta.
                if (paso.Clave != ReqVentaTextos.Verificar && paso.Clave != ReqVentaTextos.Confirmar)
                {
                    pasos.Add(paso);
                }
            }
        }

        pasos.Add(Nuevo(Verificar, "Revisar que todo quedó bien"));
        pasos.Add(Nuevo(Confirmar, "Guardar todo"));
        return pasos;
    }

    private static PasoOperacion Nuevo(string clave, string texto)
    {
        return new PasoOperacion(clave, texto, EstadoPaso.Pendiente);
    }
}
