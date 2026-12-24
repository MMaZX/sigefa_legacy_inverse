using System;
using System.Collections.Generic;
using System.Linq;
using SIGEFA.Administradores.ReqVenta;
using SIGEFA.Administradores.TransferenciaAtencion;
using SIGEFA.Conexion;

namespace SIGEFA.Administradores.AnulacionVenta;

// Anulación de una venta NO enviada a SUNAT (sin nota de crédito) en una sola transacción:
// venta, pagos, ingreso de productos, despacho, requerimiento y devolución de la transferencia.
// Repite las escrituras de frmVentas.btnAnular_Click; si cualquier paso falla no queda nada guardado.
public static class AnulacionVentaService
{
    private const int TransaccionIngresoDevolucion = 11;
    private const int TipoDocumentoIngreso = 27; // 'DIA'
    private const string SunatEnviado = "0";

    internal const string LineasSalidaSql =
        "SELECT d.codProducto, d.cantidad, p.descripcion, u.sigla FROM detallenotasalida d " +
        "INNER JOIN notasalida n ON n.codNotaSalida = d.codNotaSalida AND n.codAlmacen = d.codAlmacen " +
        "LEFT JOIN producto p ON p.codProducto = d.codProducto " +
        "LEFT JOIN unidadmedida u ON u.codUnidadMedida = d.unidadingresada " +
        "WHERE n.codNotaSalida = (SELECT MAX(codNotaSalida) FROM notasalida WHERE documentoreferencia = @id) " +
        "ORDER BY d.codDetalleSalida";

    internal const string PagosSql =
        "SELECT codPago FROM pago WHERE codNota = @id AND codAlmacen = @alm AND estado = 1 ORDER BY codPago";

    internal const string DespachosSql =
        "SELECT codDespacho, IFNULL(codReqAlmRelacionado, 0) AS codReq FROM despacho " +
        "WHERE codTablaDocRelacionada = 1 AND codDocRelacionado = @id AND IFNULL(anulado, 0) + 0 = 0";

    // Error de negocio: el mensaje se muestra tal cual y revierte la transacción.
    private sealed class AnulacionVentaRechazadaException : Exception
    {
        public AnulacionVentaRechazadaException(string mensaje)
            : base(mensaje)
        {
        }
    }

    // Reenvía al diálogo los pasos de la devolución a través del mismo medidor de segundos.
    private sealed class PasosDevolucion : IProgress<PasoOperacion>
    {
        private readonly HashSet<string> _claves;
        private readonly Avance _avance;

        public PasosDevolucion(IReadOnlyList<PasoOperacion> pasos, Avance avance)
        {
            _claves = new HashSet<string>(pasos.Select(paso => paso.Clave), StringComparer.Ordinal);
            _avance = avance;
        }

        public void Report(PasoOperacion paso)
        {
            if (paso == null || !_claves.Contains(paso.Clave))
            {
                return;
            }

            if (paso.Estado == EstadoPaso.EnCurso)
            {
                _avance.Iniciar(paso.Clave);
            }
            else if (paso.Estado == EstadoPaso.Listo)
            {
                _avance.Terminar(paso.Clave);
            }
        }
    }

    public static ResultadoOperacion Anular(AnulacionVentaDatos datos, IProgress<PasoOperacion> progreso)
    {
        return AnularEn(Db.Transaccion<ResultadoOperacion>, datos, progreso, ReqVentaRegistroErrores.Registrar);
    }

    // Núcleo con el ejecutor de transacción inyectado (pruebas). Debe confirmar si la acción termina y
    // revertir si lanza, igual que Db.Transaccion.
    public static ResultadoOperacion AnularEn(
        Func<Func<IConsultor, ResultadoOperacion>, ResultadoOperacion> transaccion,
        AnulacionVentaDatos datos,
        IProgress<PasoOperacion> progreso,
        Action<string> registrar = null)
    {
        IReadOnlyList<PasoOperacion> pasos = AnulacionVentaTextos.Pasos(datos);
        var avance = new Avance(progreso, pasos, unSoloError: true);
        try
        {
            ResultadoOperacion hecho = transaccion(tx => AnularDentro(tx, datos, pasos, avance));
            avance.Terminar(AnulacionVentaTextos.Confirmar);
            return hecho;
        }
        catch (Exception ex)
        {
            string mensaje = ex is AnulacionVentaRechazadaException
                ? ex.Message
                : "No se pudo anular la venta: " + ex.Message;
            mensaje = mensaje.TrimEnd() + " No se guardó ningún cambio.";
            avance.Fallar(mensaje);
            Registrar(registrar, datos, mensaje);
            return new ResultadoOperacion(false, mensaje);
        }
    }

    // Código del requerimiento de venta sin anular del pedido de esta venta; cero si no hay.
    internal static int BuscarRequerimiento(IConsultor tx, int codFacturaVenta, bool bloquear)
    {
        List<Dictionary<string, object>> filas = tx.Consultar(
            "SELECT r.id_req_almacen FROM factura_venta f " +
            "INNER JOIN req_almacen r ON r.codPedidoVenta = f.codPedido AND r.cod_almacen_solicitante = f.codAlmacen " +
            "WHERE f.codFacturaV = @id AND f.codPedido > 0 AND r.estado <> 12" + (bloquear ? " FOR UPDATE" : string.Empty),
            new { id = codFacturaVenta }).Get();
        if (filas.Count > 1)
        {
            throw new AnulacionVentaRechazadaException("La venta tiene más de un requerimiento. Avise a sistemas.");
        }

        return filas.Count == 0 ? 0 : filas[0].Valor<int>("id_req_almacen");
    }

    private static ResultadoOperacion AnularDentro(
        IConsultor tx, AnulacionVentaDatos datos, IReadOnlyList<PasoOperacion> pasos, Avance avance)
    {
        var parametros = new { id = datos.CodFacturaVenta, alm = datos.CodAlmacen };

        avance.Iniciar(AnulacionVentaTextos.Comprobar);
        Comprobar(tx, datos);
        avance.Terminar(AnulacionVentaTextos.Comprobar);

        avance.Iniciar(AnulacionVentaTextos.Anular);
        tx.Ejecutar("CALL AnularFacturaVenta(@id, @usuario)", new { id = datos.CodFacturaVenta, usuario = datos.CodUsuarioAutoriza });
        avance.Terminar(AnulacionVentaTextos.Anular);

        List<Dictionary<string, object>> pagos = tx.Consultar(PagosSql + " FOR UPDATE", parametros).Get();
        if (pagos.Count > 0)
        {
            avance.Iniciar(AnulacionVentaTextos.Pagos);
            foreach (Dictionary<string, object> pago in pagos)
            {
                tx.Ejecutar("CALL AnularPago(@pago)", new { pago = pago.Valor<int>("codPago") });
            }

            avance.Terminar(AnulacionVentaTextos.Pagos);
        }

        avance.Iniciar(AnulacionVentaTextos.Devolver);
        int codIngreso = DevolverProductos(tx, datos, avance);
        avance.Terminar(AnulacionVentaTextos.Devolver);

        List<Dictionary<string, object>> despachos = tx.Consultar(DespachosSql + " FOR UPDATE", parametros).Get();
        if (despachos.Count > 0)
        {
            AnularDespachoYRequerimiento(tx, datos, despachos, pasos, avance);
        }

        avance.Iniciar(AnulacionVentaTextos.Verificar);
        Verificar(tx, datos, codIngreso);
        avance.Terminar(AnulacionVentaTextos.Verificar);

        avance.Iniciar(AnulacionVentaTextos.Confirmar);
        return new ResultadoOperacion(true, "Venta anulada correctamente.");
    }

    // Vuelve a leer con bloqueo todo lo que pudo cambiar desde que se abrió la lista.
    private static void Comprobar(IConsultor tx, AnulacionVentaDatos datos)
    {
        var parametros = new { id = datos.CodFacturaVenta };
        Dictionary<string, object> venta = tx.Consultar(
            "SELECT anulado + 0 AS anulado, IFNULL(tieneNotaCredito, 'N') AS nota FROM factura_venta WHERE codFacturaV = @id FOR UPDATE",
            parametros).First();
        Exigir(venta != null, "No se encontró la venta.");
        Exigir(venta.Valor<int>("anulado") == 0, "La venta ya está anulada.");
        Exigir(venta.Valor<string>("nota") == "N", "La venta ya tiene una nota de crédito.");

        Dictionary<string, object> sunat = tx.Consultar(
            "SELECT estadosunat FROM repositorio WHERE codFacturaVenta = @id LIMIT 1 FOR UPDATE", parametros).First();
        Exigir(sunat == null || sunat.Valor<string>("estadosunat") != SunatEnviado, "La venta ya fue enviada a SUNAT. Use nota de crédito.");

        Dictionary<string, object> entregas = tx.Consultar(
            "SELECT COUNT(*) AS activas FROM entrega e INNER JOIN despacho d ON d.codDespacho = e.codDespacho " +
            "WHERE e.estado = 1 AND e.anulado = 0 AND d.codTablaDocRelacionada = 1 AND d.codDocRelacionado = @id",
            parametros).First();
        Exigir(entregas != null && entregas.Valor<int>("activas") == 0, "La venta tiene entregas activas.");
    }

    // Registra el ingreso por devolución a partir de la nota de salida de la venta.
    private static int DevolverProductos(IConsultor tx, AnulacionVentaDatos datos, Avance avance)
    {
        Dictionary<string, object> salida = tx.Consultar(
            "SELECT codNotaSalida, codAlmacen, IFNULL(serie, '') AS serie, IFNULL(numdocumento, '') AS numdocumento, moneda, " +
            "tipocambio, fechasalida, IFNULL(comentario, '') AS comentario, bruto, montodscto, igv, total, estado + 0 AS estado, " +
            "NULLIF(formapago, 0) AS formapago, fechapago, codUsuario " +
            "FROM notasalida WHERE documentoreferencia = @id ORDER BY codNotaSalida DESC LIMIT 1 FOR UPDATE",
            new { id = datos.CodFacturaVenta }).First();
        Exigir(salida != null, "La venta no tiene nota de salida.");

        Dictionary<string, object> serie = tx.Consultar(
            "SELECT codSerie FROM serie WHERE codAlmacen = @alm AND codDocumento = @doc AND estado = 1 ORDER BY preimpreso LIMIT 1",
            new { alm = datos.CodAlmacenSesion, doc = TipoDocumentoIngreso }).First();
        Exigir(serie != null, "No hay serie para el ingreso por devolución.");

        int almacen = salida.Valor<int>("codAlmacen");
        string comentario = salida.Valor<string>("comentario") ?? string.Empty;
        Dictionary<string, object> nota = tx.Consultar(
            "SET @newid = 0; " +
            "CALL GuardaNotaIngreso(@codalma, @codtran, @codtipo, @numdoc, @codref, NULL, @moneda, @tipocambio, @fechaingreso, " +
            "@comentario, @bruto, @montodscto, @igv, 0, @total, @total, 0, @estado, @formapago, @fechapago, 0, @codusu, @codser, " +
            "@serie, 0, 0, 0, NULL, NULL, 0, 0, NULL, 0, @newid); " +
            "SELECT @newid AS newid;",
            new
            {
                codalma = almacen,
                codtran = TransaccionIngresoDevolucion,
                codtipo = TipoDocumentoIngreso,
                numdoc = salida.Valor<string>("numdocumento"),
                codref = datos.CodFacturaVenta,
                moneda = salida["moneda"],
                tipocambio = salida["tipocambio"],
                fechaingreso = salida["fechasalida"],
                comentario = comentario.Length > 60 ? comentario.Substring(0, 60) : comentario,
                bruto = salida["bruto"],
                montodscto = salida["montodscto"],
                igv = salida["igv"],
                total = salida["total"],
                estado = salida["estado"],
                formapago = salida["formapago"],
                fechapago = salida["fechapago"],
                codusu = salida.Valor<int?>("codUsuario") ?? datos.CodUsuarioSesion,
                codser = serie.Valor<int>("codSerie"),
                serie = salida.Valor<string>("serie"),
            }).First();
        int codIngreso = nota == null ? 0 : Convert.ToInt32(nota["newid"]);
        Exigir(codIngreso > 0, "No se pudo registrar el ingreso de productos.");

        List<Dictionary<string, object>> lineas = tx.Consultar(
            "SELECT * FROM detallenotasalida WHERE codNotaSalida = @nota AND codAlmacen = @alm ORDER BY codDetalleSalida",
            new { nota = salida.Valor<int>("codNotaSalida"), alm = almacen }).Get();
        for (int i = 0; i < lineas.Count; i++)
        {
            InsertarLinea(tx, datos, codIngreso, lineas[i], i, avance);
        }

        return codIngreso;
    }

    private static void InsertarLinea(
        IConsultor tx, AnulacionVentaDatos datos, int codIngreso, Dictionary<string, object> linea, int indice, Avance avance)
    {
        string clave = AnulacionVentaTextos.ClaveProducto(indice);
        avance.Iniciar(clave);
        int producto = linea.Valor<int>("codProducto");
        double cantidad = linea.Valor<double>("cantidad");
        double precio = linea.Valor<double>("valorpromediosoles");
        Dictionary<string, object> res = tx.Consultar(
            "SET @newid = 0; " +
            "CALL GuardaDetalleIngreso(@codpro, @codnota, @codalma, 0, @unidad, '', @canti, @precio, @importe, @dscto1, @dscto2, " +
            "@dscto3, @montodscto, 0, 0, @importe, @precioreal, @precio, NOW(), @codusu, 0, 0, 0, 0, @newid); " +
            "SELECT @newid AS newid;",
            new
            {
                codpro = producto,
                codnota = codIngreso,
                codalma = linea.Valor<int>("codAlmacen"),
                unidad = linea.Valor<int>("unidadingresada"),
                canti = cantidad,
                precio = precio,
                importe = precio * cantidad,
                dscto1 = linea["descuento1"],
                dscto2 = linea["descuento2"],
                dscto3 = linea["descuento3"],
                montodscto = linea["montodscto"],
                precioreal = precio * datos.FactorIgv,
                codusu = linea.Valor<int>("codUser"),
            }).First();
        if (res == null || Convert.ToInt32(res["newid"]) == 0)
        {
            throw new AnulacionVentaRechazadaException("No se pudo devolver " + ReqVentaNombres.Producto(tx, producto) + ".");
        }

        avance.Terminar(clave);
    }

    private static void AnularDespachoYRequerimiento(
        IConsultor tx,
        AnulacionVentaDatos datos,
        List<Dictionary<string, object>> despachos,
        IReadOnlyList<PasoOperacion> pasos,
        Avance avance)
    {
        avance.Iniciar(AnulacionVentaTextos.Despacho);
        foreach (Dictionary<string, object> despacho in despachos)
        {
            tx.Ejecutar("CALL AnulacionDespacho(@despacho)", new { despacho = despacho.Valor<int>("codDespacho") });
        }

        avance.Terminar(AnulacionVentaTextos.Despacho);

        int codReq = BuscarRequerimiento(tx, datos.CodFacturaVenta, true);
        if (codReq == 0)
        {
            ExigirSinRequerimientoPendiente(tx, despachos);
            return;
        }

        // Igual que la ruta legacy: solo se anula el requerimiento que tiene una transferencia por devolver.
        int porDevolver = ReqVentaConsultas.ObtenerTransferencias(tx, codReq, true)
            .Count(ReqVentaAnulacionConExtorno.PorDevolverDeVenta);
        if (porDevolver == 0)
        {
            return;
        }

        Exigir(porDevolver == 1, "El requerimiento " + codReq + " tiene más de una transferencia activa. Avise a sistemas.");
        ResultadoAnulacion devolucion = ReqVentaAnulacionConExtorno.AnularDesdeVenta(
            tx, codReq, datos.CodUsuarioSesion, new PasosDevolucion(pasos, avance));
        Exigir(devolucion.Ok, devolucion.Mensaje);
    }

    // El despacho apunta a un requerimiento que no se encontró por el pedido: solo se admite si ya está anulado.
    private static void ExigirSinRequerimientoPendiente(IConsultor tx, List<Dictionary<string, object>> despachos)
    {
        foreach (int codReq in despachos.Select(despacho => despacho.Valor<int>("codReq")).Where(codigo => codigo > 0))
        {
            Dictionary<string, object> requerimiento = tx.Consultar(
                "SELECT estado FROM req_almacen WHERE id_req_almacen = @req FOR UPDATE", new { req = codReq }).First();
            Exigir(
                requerimiento == null || requerimiento.Valor<int>("estado") == ReqVentaReglas.Anulado,
                "No se pudo anular el requerimiento " + codReq + ". Avise a sistemas.");
        }
    }

    private static void Verificar(IConsultor tx, AnulacionVentaDatos datos, int codIngreso)
    {
        Dictionary<string, object> fila = tx.Consultar(
            "SELECT (SELECT anulado + 0 FROM factura_venta WHERE codFacturaV = @id) AS anulada, " +
            "(SELECT COUNT(*) FROM pago WHERE codNota = @id AND codAlmacen = @alm AND estado = 1) AS pagos, " +
            "(SELECT COUNT(*) FROM detallenotaingreso WHERE codNotaIngreso = @ingreso) AS lineasIngreso, " +
            "(SELECT COUNT(*) FROM detallenotasalida d INNER JOIN notasalida n ON n.codNotaSalida = d.codNotaSalida AND n.codAlmacen = d.codAlmacen " +
            "WHERE n.codNotaSalida = (SELECT MAX(codNotaSalida) FROM notasalida WHERE documentoreferencia = @id)) AS lineasSalida",
            new { id = datos.CodFacturaVenta, alm = datos.CodAlmacen, ingreso = codIngreso }).First();
        bool cuadra = fila != null
            && fila.Valor<int>("anulada") == 1
            && fila.Valor<int>("pagos") == 0
            && fila.Valor<int>("lineasIngreso") == fila.Valor<int>("lineasSalida");
        Exigir(cuadra, "Al revisar, algo no cuadra. Avise a sistemas.");
    }

    private static void Exigir(bool cumple, string mensaje)
    {
        if (!cumple)
        {
            throw new AnulacionVentaRechazadaException(mensaje);
        }
    }

    private static void Registrar(Action<string> registrar, AnulacionVentaDatos datos, string mensaje)
    {
        if (registrar == null)
        {
            return;
        }

        try
        {
            registrar("Anulación de venta | Venta: " + datos.CodFacturaVenta + " | Usuario: " + datos.CodUsuarioAutoriza + " | " + mensaje);
        }
        catch
        {
            // Un registrador defectuoso no debe ocultar el resultado de la anulación.
        }
    }
}
