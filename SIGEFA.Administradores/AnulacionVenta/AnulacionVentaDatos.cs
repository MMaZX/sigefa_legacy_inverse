using System.Collections.Generic;
using SIGEFA.Administradores.ReqVenta;
using SIGEFA.Administradores.TransferenciaAtencion;
using SIGEFA.Conexion;

namespace SIGEFA.Administradores.AnulacionVenta;

// Entrada de la anulación y lo que muestra el diálogo de pasos. La parte de presentación es solo lectura:
// el servicio vuelve a leer todo con bloqueo dentro de su transacción.
public sealed class AnulacionVentaDatos
{
    public int CodFacturaVenta { get; set; }

    public int CodAlmacen { get; set; }

    // Usuario que autorizó la anulación (queda en la venta).
    public int CodUsuarioAutoriza { get; set; }

    // Usuario de la sesión (queda en el requerimiento y la devolución).
    public int CodUsuarioSesion { get; set; }

    public int CodAlmacenSesion { get; set; }

    // 1 + IGV/100 de la configuración, para el precio real del ingreso.
    public double FactorIgv { get; set; }

    public string NombreAlmacen { get; set; }

    public List<LineaTransferencia> Productos { get; } = new List<LineaTransferencia>();

    public bool TienePagos { get; set; }

    public bool TieneDespacho { get; set; }

    // Cero cuando no hay requerimiento que anular.
    public int CodRequerimiento { get; set; }

    public ReqVentaAnulacionDatos Devolucion { get; set; }

    // Completa lo que el diálogo muestra a partir de CodFacturaVenta y CodAlmacen.
    public AnulacionVentaDatos Cargar(IConsultor consultor)
    {
        var parametros = new { id = CodFacturaVenta, alm = CodAlmacen };
        Dictionary<string, object> almacen = consultor.Consultar(
            "SELECT nombre FROM almacen WHERE codAlmacen = @alm", parametros).First();
        NombreAlmacen = almacen == null ? null : almacen.Valor<string>("nombre");

        Productos.Clear();
        foreach (Dictionary<string, object> fila in consultor.Consultar(AnulacionVentaService.LineasSalidaSql, parametros).Get())
        {
            Productos.Add(new LineaTransferencia
            {
                CodProducto = fila.Valor<int>("codProducto"),
                Cantidad = fila.Valor<double>("cantidad"),
                Descripcion = fila.Valor<string>("descripcion"),
                Unidad = fila.Valor<string>("sigla"),
            });
        }

        TienePagos = consultor.Consultar(AnulacionVentaService.PagosSql, parametros).Get().Count > 0;
        TieneDespacho = consultor.Consultar(AnulacionVentaService.DespachosSql, parametros).Get().Count > 0;
        CodRequerimiento = TieneDespacho ? AnulacionVentaService.BuscarRequerimiento(consultor, CodFacturaVenta, false) : 0;
        Devolucion = CodRequerimiento > 0 ? ReqVentaAnulacionDatos.Cargar(consultor, CodRequerimiento) : null;
        return this;
    }
}
