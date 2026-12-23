using System.Collections.Generic;
using SIGEFA.Administradores.TransferenciaAtencion;
using SIGEFA.Conexion;

namespace SIGEFA.Administradores.ReqVenta;

// Lo que el diálogo de progreso muestra al anular: nombres de almacén y productos.
// Solo lectura y solo presentación: la anulación vuelve a leer todo con bloqueo dentro de su transacción.
public sealed class ReqVentaAnulacionDatos
{
    public string NombreAlmacenSolicitante { get; set; }

    public string NombreAlmacenDespacho { get; set; }

    // Líneas de la transferencia que se va a devolver (estado 13), en el mismo orden en que se registran.
    public List<LineaTransferencia> Devolucion { get; } = new List<LineaTransferencia>();

    // Líneas con stock reservado que se libera (estado 7), en el mismo orden en que se liberan.
    public List<LineaTransferencia> Reserva { get; } = new List<LineaTransferencia>();

    public static ReqVentaAnulacionDatos Cargar(int codReq)
    {
        return Db.Transaccion(tx => Cargar(tx, codReq));
    }

    public static ReqVentaAnulacionDatos Cargar(IConsultor consultor, int codReq)
    {
        var datos = new ReqVentaAnulacionDatos();
        Dictionary<string, object> requerimiento = ReqVentaConsultas.ObtenerRequerimiento(consultor, codReq, false);
        if (requerimiento == null)
        {
            return datos;
        }

        datos.NombreAlmacenSolicitante = NombreAlmacen(consultor, requerimiento.Valor<int>("cod_almacen_solicitante"));
        datos.NombreAlmacenDespacho = NombreAlmacen(consultor, requerimiento.Valor<int>("cod_almacen_despacho"));

        foreach (Dictionary<string, object> detalle in ReqVentaConsultas.ObtenerDetalle(consultor, codReq))
        {
            decimal reservada = detalle.Valor<decimal>("cantidad_pendiente_aprobada");
            if (reservada > 0)
            {
                datos.Reserva.Add(Linea(consultor, detalle.Valor<int>("cod_producto"), detalle.Valor<int>("cod_unidad"), reservada));
            }
        }

        foreach (Dictionary<string, object> transferencia in ReqVentaConsultas.ObtenerTransferencias(consultor, codReq, false))
        {
            if (transferencia.Valor<bool>("tiene_extorno"))
            {
                continue;
            }

            List<Dictionary<string, object>> lineas = consultor.Consultar(
                "SELECT codProducto, unidadingresada, cantidad FROM detalletransferencia WHERE codTransDir = @id ORDER BY codDetalleTransDir",
                new { id = transferencia.Valor<int>("codTransDir") }).Get();
            foreach (Dictionary<string, object> linea in lineas)
            {
                datos.Devolucion.Add(Linea(consultor, linea.Valor<int>("codProducto"), linea.Valor<int>("unidadingresada"), linea.Valor<decimal>("cantidad")));
            }
        }

        return datos;
    }

    private static string NombreAlmacen(IConsultor consultor, int codAlmacen)
    {
        Dictionary<string, object> fila = consultor.Consultar(
            "SELECT nombre FROM almacen WHERE codAlmacen = @alm",
            new { alm = codAlmacen }).First();
        return fila == null ? null : fila.Valor<string>("nombre");
    }

    private static LineaTransferencia Linea(IConsultor consultor, int codProducto, int codUnidad, decimal cantidad)
    {
        Dictionary<string, object> fila = consultor.Consultar(
            "SELECT p.descripcion, u.sigla FROM producto p LEFT JOIN unidadmedida u ON u.codUnidadMedida = @und WHERE p.codProducto = @prod",
            new { und = codUnidad, prod = codProducto }).First();
        return new LineaTransferencia
        {
            CodProducto = codProducto,
            Cantidad = (double)cantidad,
            Descripcion = fila == null ? null : fila.Valor<string>("descripcion"),
            Unidad = fila == null ? null : fila.Valor<string>("sigla"),
        };
    }
}
