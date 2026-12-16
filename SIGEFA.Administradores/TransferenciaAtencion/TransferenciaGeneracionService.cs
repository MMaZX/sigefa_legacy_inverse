using System;
using System.Collections.Generic;
using System.Linq;
using SIGEFA.Administradores.ReqVenta;
using SIGEFA.Conexion;

namespace SIGEFA.Administradores.TransferenciaAtencion;

// Generar una transferencia directa desde un requerimiento de almacén (botón "Generar TD"), en UNA sola
// transacción explícita (ODD transferencia-generar-td-escudo):
//  S1  transferencia, registro en el requerimiento, detalle completo, cantidades pendientes y estado del
//      requerimiento se confirman juntos o se revierten juntos.
//  S2  se bloquean el requerimiento y sus líneas (SELECT ... FOR UPDATE) y se relee cantidad_pendiente: un
//      segundo clic o una segunda PC ve el pendiente ya descontado y no escribe nada. Un requerimiento puede
//      tener varias transferencias (se despacha por partes), por eso el candado es por cantidad.
//  S3  la numeración de la serie 14 del almacén de despacho se lee con FOR UPDATE.
//  S4  si falla cualquier producto del detalle se revierte todo.
//  S6  una revisión con SQL plano antes de confirmar.
// Los CALL posicionales son los mismos de ReqVentaAprobacion, ya verificados contra information_schema.
public static class TransferenciaGeneracionService
{
    private const int TipoDocumentoTransferencia = 14;
    private const int EstadoRequerimientoPendiente = 7;
    private const int EstadoRequerimientoAnulado = 12;
    private const int EstadoRequerimientoConTransferencia = 10;
    private const double Tolerancia = 0.0005;

    private sealed class LineaCalculada
    {
        public LineaGeneracion Origen;
        public double Precio;
        public double Subtotal;
        public double ValorVenta;
        public double Igv;
        public double PrecioReal;
        public double ValoReal;
    }

    private sealed class Preparacion
    {
        public int CodSerie;
        public string Serie;
        public string Numero;
        public double Bruto;
        public double Igv;
        public double Total;
        public readonly List<LineaCalculada> Lineas = new List<LineaCalculada>();
    }

    // Genera contra la base configurada. Corre dentro del Task.Run del diálogo.
    public static ResultadoOperacion Generar(DatosGeneracionTransferencia datos, IProgress<PasoOperacion> progreso)
    {
        return GenerarEn(Db.Transaccion<ResultadoOperacion>, datos, progreso, ReqVentaRegistroErrores.Registrar);
    }

    // Núcleo con el ejecutor de transacción inyectado (pruebas). El ejecutor debe confirmar si la acción
    // termina y revertir si lanza, igual que Db.Transaccion.
    public static ResultadoOperacion GenerarEn(
        Func<Func<IConsultor, ResultadoOperacion>, ResultadoOperacion> transaccion,
        DatosGeneracionTransferencia datos,
        IProgress<PasoOperacion> progreso,
        Action<string> registrar = null)
    {
        var avance = new Avance(progreso, TransferenciaAtencionTextos.PasosGeneracion(datos));
        try
        {
            ResultadoOperacion hecho = transaccion(tx => GenerarDentro(tx, datos, avance));
            avance.Terminar(TransferenciaAtencionTextos.Confirmar);
            return new ResultadoOperacion(true, hecho.Mensaje);
        }
        catch (Exception ex)
        {
            string mensaje = TransferenciaAtencionService.Describir("generar la transferencia", ex);
            avance.Fallar(mensaje);
            Registrar(registrar, datos, mensaje);
            return new ResultadoOperacion(false, mensaje);
        }
    }

    private static ResultadoOperacion GenerarDentro(IConsultor tx, DatosGeneracionTransferencia datos, Avance avance)
    {
        if (datos == null)
        {
            throw new AtencionRechazadaException("Faltan los datos de la transferencia.");
        }

        avance.Iniciar(TransferenciaAtencionTextos.Comprobar);
        ValidarDatos(datos);
        BloquearYValidarRequerimiento(tx, datos);
        avance.Terminar(TransferenciaAtencionTextos.Comprobar);

        avance.Iniciar(TransferenciaAtencionTextos.PrepararGeneracion);
        Preparacion preparacion = Preparar(tx, datos);
        avance.Terminar(TransferenciaAtencionTextos.PrepararGeneracion);

        avance.Iniciar(TransferenciaAtencionTextos.CrearTransferencia);
        int codTransferencia = CrearTransferencia(tx, datos, preparacion);
        avance.Terminar(TransferenciaAtencionTextos.CrearTransferencia);

        for (int i = 0; i < preparacion.Lineas.Count; i++)
        {
            string clave = TransferenciaAtencionTextos.ClaveProductoTransferencia(i);
            avance.Iniciar(clave);
            GuardarDetalle(tx, datos, codTransferencia, preparacion.Lineas[i]);
            avance.Terminar(clave);
        }

        avance.Iniciar(TransferenciaAtencionTextos.ActualizarRequerimiento);
        tx.Ejecutar("CALL ActualizaCantidadPendienteReqAlmacen(@codReq)", Parametros("codReq", datos.CodRequerimiento));
        tx.Ejecutar(
            "CALL ActualizaEstadoReqAlmacen(@codReq, @estado)",
            Parametros("codReq", datos.CodRequerimiento, "estado", EstadoRequerimientoConTransferencia));
        avance.Terminar(TransferenciaAtencionTextos.ActualizarRequerimiento);

        avance.Iniciar(TransferenciaAtencionTextos.Verificar);
        Verificar(tx, datos, codTransferencia);
        avance.Terminar(TransferenciaAtencionTextos.Verificar);

        avance.Iniciar(TransferenciaAtencionTextos.Confirmar);
        return new ResultadoOperacion(true, "Transferencia " + preparacion.Serie + "-" + preparacion.Numero + " generada.");
    }

    private static void ValidarDatos(DatosGeneracionTransferencia datos)
    {
        if (datos.CodRequerimiento <= 0)
        {
            throw new AtencionRechazadaException("No se pudo identificar el requerimiento.");
        }

        if (datos.CodUsuario <= 0)
        {
            throw new AtencionRechazadaException("Falta saber quién genera la transferencia.");
        }

        if (datos.Lineas.Count == 0)
        {
            throw new AtencionRechazadaException("No hay cantidades para enviar.");
        }
    }

    // S2: bloquea el requerimiento y sus líneas, y compara lo pedido con lo que de verdad queda pendiente.
    private static void BloquearYValidarRequerimiento(IConsultor tx, DatosGeneracionTransferencia datos)
    {
        Dictionary<string, object> requerimiento = tx.Consultar(
            "SELECT estado FROM req_almacen WHERE id_req_almacen = @codReq FOR UPDATE",
            Parametros("codReq", datos.CodRequerimiento)).First();
        if (requerimiento == null)
        {
            throw new AtencionRechazadaException("No se encontró el requerimiento " + datos.CodRequerimiento + ".");
        }

        int estado = Entero(requerimiento, "estado");
        if (estado == EstadoRequerimientoPendiente || estado == EstadoRequerimientoAnulado)
        {
            throw new AtencionRechazadaException("Este requerimiento ya no permite generar transferencias.");
        }

        IList<Dictionary<string, object>> filas = tx.Consultar(
            "SELECT id_det_req_almacen AS codDetalle, cantidad_pendiente AS pendiente " +
            "FROM detalle_req_almacen WHERE id_req_almacen = @codReq FOR UPDATE",
            Parametros("codReq", datos.CodRequerimiento)).Get();
        var pendientes = new Dictionary<int, double>();
        foreach (Dictionary<string, object> fila in filas)
        {
            pendientes[Entero(fila, "codDetalle")] = Numero(fila, "pendiente");
        }

        foreach (LineaGeneracion linea in datos.Lineas)
        {
            ValidarLinea(linea, pendientes);
        }
    }

    private static void ValidarLinea(LineaGeneracion linea, Dictionary<int, double> pendientes)
    {
        string nombre = string.IsNullOrWhiteSpace(linea.Descripcion) ? "producto " + linea.CodProducto : linea.Descripcion.Trim();
        double pendiente;
        if (!pendientes.TryGetValue(linea.CodDetalle, out pendiente))
        {
            throw new AtencionRechazadaException("El producto " + nombre + " ya no está en el requerimiento.");
        }

        if (linea.Cantidad <= 0)
        {
            throw new AtencionRechazadaException("La cantidad de " + nombre + " debe ser mayor que cero.");
        }

        if (linea.Cantidad > pendiente + Tolerancia)
        {
            throw new AtencionRechazadaException(
                "De " + nombre + " solo quedan " + pendiente.ToString("0.####") + " por enviar y se quieren enviar " +
                linea.Cantidad.ToString("0.####") + ". Puede que otra persona ya haya generado esa transferencia.");
        }
    }

    // Serie (con candado) y precios: monto bruto, IGV y total como obtenerDetalleParaTransferencia del legacy.
    private static Preparacion Preparar(IConsultor tx, DatosGeneracionTransferencia datos)
    {
        var preparacion = new Preparacion();
        IList<Dictionary<string, object>> series = tx.Consultar(
            "SELECT codSerie, serie, numeracion FROM serie " +
            "WHERE codAlmacen = @alm AND codDocumento = @doc AND estado = 1 ORDER BY preimpreso DESC FOR UPDATE",
            Parametros("alm", datos.AlmacenOrigen, "doc", TipoDocumentoTransferencia)).Get();
        if (series == null || series.Count == 0)
        {
            throw new AtencionRechazadaException("No hay una serie de transferencias creada para el almacén de despacho.");
        }

        // El legacy recorre las filas y se queda con la última.
        Dictionary<string, object> serie = series[series.Count - 1];
        preparacion.CodSerie = Entero(serie, "codSerie");
        preparacion.Serie = Texto(serie, "serie");
        preparacion.Numero = Entero(serie, "numeracion").ToString().PadLeft(6, '0');

        double factorIgv = datos.IgvPorcentaje / 100.0 + 1.0;
        foreach (LineaGeneracion linea in datos.Lineas)
        {
            Dictionary<string, object> precio = tx.Consultar(
                "CALL MuestraUltimoPrecioCompraPorProductoyUnidad(@prod, @und, 0)",
                Parametros("prod", linea.CodProducto, "und", linea.CodUnidad)).First();
            var calculada = Calcular(linea, Numero(precio, "ultimo_precio_compra"), factorIgv);
            preparacion.Lineas.Add(calculada);
            preparacion.Bruto += calculada.Subtotal;
            preparacion.Igv += calculada.Igv;
            preparacion.Total += calculada.Subtotal;
        }

        return preparacion;
    }

    private static LineaCalculada Calcular(LineaGeneracion linea, double ultimoPrecio, double factorIgv)
    {
        var calculada = new LineaCalculada { Origen = linea, Precio = ultimoPrecio };
        calculada.Subtotal = ultimoPrecio * linea.Cantidad;
        calculada.ValorVenta = calculada.Subtotal / factorIgv;
        calculada.PrecioReal = calculada.Subtotal / linea.Cantidad;
        calculada.ValoReal = calculada.ValorVenta / linea.Cantidad;
        calculada.Igv = calculada.Subtotal - calculada.ValorVenta;
        return calculada;
    }

    private static int CrearTransferencia(IConsultor tx, DatosGeneracionTransferencia datos, Preparacion preparacion)
    {
        DateTime ahora = DateTime.Now;
        Dictionary<string, object> fila = tx.Consultar(
            "SET @newid = 0; " +
            "CALL GuardaTransferencia(@almOrig, 14, @almDest, 1, 0, @fechaEnvio, @fechaEntrega, '', @comentario, " +
            "@bruto, 0, @igv, @total, 1, 0, @fechaPago, 0, @codUser, @codSerie, @serie, @numDoc, " +
            "@codReq, NULL, @newid); " +
            "SELECT @newid AS newid;",
            Parametros(
                "almOrig", datos.AlmacenOrigen,
                "almDest", datos.AlmacenDestino,
                "fechaEnvio", ahora,
                "fechaEntrega", ahora,
                "comentario", Recortar(datos.Comentario, 110),
                "bruto", preparacion.Bruto,
                "igv", preparacion.Igv,
                "total", preparacion.Total,
                "fechaPago", ahora.Date,
                "codUser", datos.CodUsuario,
                "codSerie", preparacion.CodSerie,
                "serie", preparacion.Serie,
                "numDoc", preparacion.Numero,
                "codReq", datos.CodRequerimiento)).First();
        int codTransferencia = Entero(fila, "newid");
        if (codTransferencia <= 0)
        {
            throw new AtencionRechazadaException("No se pudo crear la transferencia.");
        }

        tx.Ejecutar(
            "CALL RegistrarTransferenciaRequerimientoAlmacen(@codReq, @codTrans, @codUser)",
            Parametros("codReq", datos.CodRequerimiento, "codTrans", codTransferencia, "codUser", datos.CodUsuario));
        return codTransferencia;
    }

    private static void GuardarDetalle(IConsultor tx, DatosGeneracionTransferencia datos, int codTransferencia, LineaCalculada linea)
    {
        Dictionary<string, object> fila = tx.Consultar(
            "SET @newid = 0; " +
            "CALL GuardaDetalleTransferencia(@codProd, @codTrans, @almOrig, @und, @almDest, '', @cant, @precio, " +
            "@subtotal, 0, 0, 0, 0, @igv, @importe, @precioReal, @valoReal, @codUser, @cantPend, 0, 0, " +
            "@promedio, @codDet, @newid); " +
            "SELECT @newid AS newid;",
            Parametros(
                "codProd", linea.Origen.CodProducto,
                "codTrans", codTransferencia,
                "almOrig", datos.AlmacenOrigen,
                "und", linea.Origen.CodUnidad,
                "almDest", datos.AlmacenDestino,
                "cant", linea.Origen.Cantidad,
                "precio", linea.Precio,
                "subtotal", linea.Subtotal,
                "igv", linea.Igv,
                "importe", linea.Subtotal,
                "precioReal", linea.PrecioReal,
                "valoReal", linea.ValoReal,
                "codUser", datos.CodUsuario,
                "cantPend", linea.Origen.Cantidad,
                "promedio", linea.Precio,
                "codDet", linea.Origen.CodDetalle)).First();
        if (Entero(fila, "newid") <= 0)
        {
            throw new AtencionRechazadaException("No se pudo guardar el producto " + linea.Origen.CodProducto + " en la transferencia.");
        }
    }

    // S6: revisión con SQL plano dentro de la misma transacción.
    private static void Verificar(IConsultor tx, DatosGeneracionTransferencia datos, int codTransferencia)
    {
        Dictionary<string, object> fila = tx.Consultar(
            "SELECT 1 AS verifGeneracion, " +
            "(SELECT COUNT(*) FROM transferencia WHERE codTransDir = @codTrans AND id_req_almacen = @codReq " +
            "AND pendiente + 0 = 1 AND estado + 0 = 1) AS valida, " +
            "(SELECT COUNT(*) FROM detalletransferencia WHERE codTransDir = @codTrans) AS lineas, " +
            "(SELECT IFNULL(SUM(cantidad), 0) FROM detalletransferencia WHERE codTransDir = @codTrans) AS cantidad, " +
            "(SELECT COUNT(*) FROM detalle_req_almacen WHERE id_req_almacen = @codReq AND cantidad_pendiente < 0) AS negativos",
            Parametros("codTrans", codTransferencia, "codReq", datos.CodRequerimiento)).First();
        var problemas = new List<string>();
        int lineas = datos.Lineas.Count;
        double cantidad = datos.Lineas.Sum(linea => linea.Cantidad);

        Exigir(problemas, Entero(fila, "valida") == 1, "la transferencia no quedó pendiente y ligada al requerimiento");
        Exigir(problemas, Entero(fila, "lineas") == lineas, "la transferencia tiene " + Entero(fila, "lineas") + " productos (deben ser " + lineas + ")");
        Exigir(problemas, Math.Abs(Numero(fila, "cantidad") - cantidad) < Tolerancia, "la cantidad guardada es " + Numero(fila, "cantidad") + " (debe ser " + cantidad + ")");
        Exigir(problemas, Entero(fila, "negativos") == 0, "el requerimiento quedó con cantidades pendientes negativas");
        if (problemas.Count > 0)
        {
            throw new AtencionRechazadaException("Al revisar, algo no cuadra: " + string.Join("; ", problemas) + ".");
        }
    }

    private static void Exigir(List<string> problemas, bool cuadra, string mensaje)
    {
        if (!cuadra)
        {
            problemas.Add(mensaje);
        }
    }

    private static void Registrar(Action<string> registrar, DatosGeneracionTransferencia datos, string mensaje)
    {
        if (registrar == null)
        {
            return;
        }

        int codReq = datos == null ? 0 : datos.CodRequerimiento;
        int codUsuario = datos == null ? 0 : datos.CodUsuario;
        try
        {
            registrar("generar la transferencia | Requerimiento: " + codReq + " | Usuario: código " + codUsuario + " | " + mensaje);
        }
        catch
        {
            // Un registrador defectuoso no debe ocultar el resultado.
        }
    }

    private static int Entero(Dictionary<string, object> fila, string clave)
    {
        return (int)Math.Round(Numero(fila, clave));
    }

    private static double Numero(Dictionary<string, object> fila, string clave)
    {
        object valor;
        if (fila == null || !fila.TryGetValue(clave, out valor) || valor == null || valor == DBNull.Value)
        {
            return 0;
        }

        try
        {
            return Convert.ToDouble(valor);
        }
        catch
        {
            return 0;
        }
    }

    private static string Texto(Dictionary<string, object> fila, string clave)
    {
        object valor;
        if (fila == null || !fila.TryGetValue(clave, out valor) || valor == null || valor == DBNull.Value)
        {
            return string.Empty;
        }

        return Convert.ToString(valor);
    }

    private static string Recortar(string texto, int maximo)
    {
        string limpio = texto ?? string.Empty;
        return limpio.Length > maximo ? limpio.Substring(0, maximo) : limpio;
    }

    private static Dictionary<string, object> Parametros(params object[] paresNombreValor)
    {
        var parametros = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < paresNombreValor.Length; i += 2)
        {
            parametros[(string)paresNombreValor[i]] = paresNombreValor[i + 1];
        }

        return parametros;
    }
}
