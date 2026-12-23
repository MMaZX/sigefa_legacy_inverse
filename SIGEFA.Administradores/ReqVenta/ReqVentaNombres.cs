using System;
using System.Collections.Generic;
using SIGEFA.Conexion;

namespace SIGEFA.Administradores.ReqVenta;

// Cómo se nombran productos, almacenes y cantidades en los mensajes que lee quien usa el sistema.
// Si el nombre no se puede leer, se muestra el código: un mensaje de error nunca debe fallar por esto.
internal static class ReqVentaNombres
{
    // "CURVA SAP 2 1/2 PAVCO (código 5064)".
    public static string Producto(IConsultor consultor, int codProducto)
    {
        string nombre = Leer(consultor, "SELECT descripcion AS nombre FROM producto WHERE codProducto = @id /* verifNombreProducto */", codProducto);
        return nombre == null ? "el producto con código " + codProducto : nombre + " (código " + codProducto + ")";
    }

    // Nombre completo del almacén: "ALMACEN D36-LM".
    public static string Almacen(IConsultor consultor, int codAlmacen)
    {
        string nombre = Leer(consultor, "SELECT nombre FROM almacen WHERE codAlmacen = @id /* verifNombreAlmacen */", codAlmacen);
        return nombre ?? "el almacén " + codAlmacen;
    }

    public static string Cantidad(decimal cantidad)
    {
        return cantidad.ToString("0.####");
    }

    private static string Leer(IConsultor consultor, string sql, int id)
    {
        try
        {
            Dictionary<string, object> fila = consultor.Consultar(sql, new { id = id }).First();
            string nombre = fila == null ? null : fila.Valor<string>("nombre");
            return string.IsNullOrWhiteSpace(nombre) ? null : nombre.Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
