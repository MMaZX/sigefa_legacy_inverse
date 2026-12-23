using System;
using System.Collections.Generic;

namespace SIGEFA.Administradores.TransferenciaAtencion;

// Línea de la transferencia tal como la muestra la grilla del formulario. El formulario la extrae en el
// hilo de la interfaz; el servicio no toca controles.
public sealed class LineaTransferencia
{
    public int CodProducto { get; set; }

    public int CodUnidad { get; set; }

    // Nombre del producto y de la unidad tal como los muestra la grilla; solo sirven para el panel de pasos.
    public string Descripcion { get; set; } = string.Empty;

    public string Unidad { get; set; } = string.Empty;

    public string SerieLote { get; set; } = "0";

    public double Cantidad { get; set; }

    public double PrecioUnitario { get; set; }

    // Columna "importe" de la grilla (subtotal de la línea).
    public double Subtotal { get; set; }

    public double Descuento1 { get; set; }

    public double Descuento2 { get; set; }

    public double Descuento3 { get; set; }

    public double Igv { get; set; }

    // Columna "precioventa" de la grilla (importe que se guarda en la nota de salida).
    public double ImporteVenta { get; set; }

    public double PrecioReal { get; set; }

    public double ValoReal { get; set; }
}

// Datos para aceptar una transferencia entre almacenes. Es un DTO puro: el servicio relee el estado de la
// transferencia dentro de la transacción y no confía en lo que la pantalla creía.
public sealed class DatosAceptacionTransferencia
{
    public int CodTransferencia { get; set; }

    // Requerimiento de almacén que originó la transferencia; 0 si no hay.
    public int CodRequerimientoAlmacen { get; set; }

    // Quien autorizó (el usuario que escribió su clave en frmAutorizacion).
    public int CodUsuarioAtiende { get; set; }

    // Quien creó la transferencia (va en las notas, como en el legacy).
    public int CodUsuarioTransferencia { get; set; }

    // Usuario de la sesión (va en el detalle de las notas, como en el legacy).
    public int CodUsuarioSesion { get; set; }

    public int CodSucursal { get; set; }

    public int AlmacenOrigen { get; set; }

    public int AlmacenDestino { get; set; }

    // Nombres de los almacenes; solo sirven para el panel de pasos.
    public string NombreAlmacenOrigen { get; set; } = string.Empty;

    public string NombreAlmacenDestino { get; set; } = string.Empty;

    public int CodTransaccion { get; set; }

    public int CodTipoDocumento { get; set; }

    public int CodSerie { get; set; }

    public string Serie { get; set; } = string.Empty;

    public string NumeroDocumento { get; set; } = string.Empty;

    // Moneda de la nota de salida (1 soles, 2 dólares). La nota de ingreso va siempre en 1, como el legacy.
    public int Moneda { get; set; } = 1;

    public DateTime Fecha { get; set; }

    public string Comentario { get; set; } = string.Empty;

    public double MontoBruto { get; set; }

    public double Total { get; set; }

    public List<LineaTransferencia> Lineas { get; } = new List<LineaTransferencia>();
}

// Datos para rechazar una transferencia entre almacenes.
public sealed class DatosRechazoTransferencia
{
    public int CodTransferencia { get; set; }

    public int CodRequerimientoAlmacen { get; set; }

    public int CodUsuarioAtiende { get; set; }

    public string Motivo { get; set; } = string.Empty;
}

// Línea que viaja en la transferencia generada desde un requerimiento.
public sealed class LineaGeneracion
{
    // Código de la línea del requerimiento (id_det_req_almacen).
    public int CodDetalle { get; set; }

    public int CodProducto { get; set; }

    public int CodUnidad { get; set; }

    // Cantidad a enviar en esta transferencia.
    public double Cantidad { get; set; }

    // Nombre del producto y de la unidad tal como los muestra la pantalla; solo sirven para el panel de pasos.
    public string Descripcion { get; set; } = string.Empty;

    public string Unidad { get; set; } = string.Empty;
}

// Datos para generar una transferencia directa desde un requerimiento de almacén (botón "Generar TD").
// El servicio relee las cantidades pendientes dentro de la transacción: no confía en lo que mostraba la pantalla.
public sealed class DatosGeneracionTransferencia
{
    public int CodRequerimiento { get; set; }

    public int CodUsuario { get; set; }

    public int AlmacenOrigen { get; set; }

    public int AlmacenDestino { get; set; }

    // Comentario ya armado por la pantalla (se recorta a 110 caracteres, como el legacy).
    public string Comentario { get; set; } = string.Empty;

    // Porcentaje de IGV de la configuración (18 para 18 %).
    public double IgvPorcentaje { get; set; } = 18.0;

    public List<LineaGeneracion> Lineas { get; } = new List<LineaGeneracion>();
}
