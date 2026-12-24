using System;
using System.Collections.Generic;
using SIGEFA.Administradores.TransferenciaAtencion;
using SIGEFA.Conexion;

namespace SIGEFA.Administradores.ReqVenta;

// Anulación de un requerimiento de venta aprobado (estado 13) generando el extorno (T2d).
// Trabaja sobre UNA conexión y UNA transacción recibida por parámetro.
// Si cualquier paso falla, no hace commit ni rollback internos: devuelve un ResultadoAnulacion con error legible
// para que el llamador ejecute el rollback total de la transacción.
public static class ReqVentaAnulacionConExtorno
{
    private static class Constantes
    {
        public const int TipoDocExtornacion = 50; // 'DET'
        public const int TransaccionTransferencia = 15;
    }

    // Anula con extorno informando cada paso al progreso (puede ser null).
    // MarcarAnulado solo se inicia aquí: lo marca Listo el servicio tras confirmar.
    public static ResultadoAnulacion AnularConExtorno(IConsultor consultor, int codReq, int codUser, IProgress<PasoOperacion> progreso = null)
    {
        return Validar(consultor, codReq, codUser, progreso, false);
    }

    // Entrada para anular una venta: el requerimiento ya facturado puede estar en cualquier estado sin anular
    // (lo habitual es 11) y solo cuenta la transferencia aprobada.
    public static ResultadoAnulacion AnularDesdeVenta(IConsultor consultor, int codReq, int codUser, IProgress<PasoOperacion> progreso = null)
    {
        return Validar(consultor, codReq, codUser, progreso, true);
    }

    // Transferencia original que la anulación de una venta debe devolver: aprobada, activa y sin extorno.
    internal static bool PorDevolverDeVenta(Dictionary<string, object> transferencia)
    {
        return !transferencia.Valor<bool>("tiene_extorno")
            && transferencia.Valor<int>("estado") == 1
            && transferencia.Valor<int>("pendiente") == 0;
    }

    private static ResultadoAnulacion Validar(
        IConsultor consultor, int codReq, int codUser, IProgress<PasoOperacion> progreso, bool desdeVenta)
    {
        if (consultor == null)
        {
            return Fallo("El consultor es obligatorio.");
        }

        if (codReq <= 0)
        {
            return Fallo("El requerimiento debe ser mayor que cero.");
        }

        if (codUser <= 0)
        {
            return Fallo("El usuario que anula debe ser mayor que cero.");
        }

        try
        {
            return Ejecutar(consultor, codReq, codUser, progreso, desdeVenta);
        }
        catch (Exception ex)
        {
            return Fallo("No se pudo anular con extorno el requerimiento " + codReq + ": " + MensajeConCausa(ex));
        }
    }

    private static ResultadoAnulacion Ejecutar(
        IConsultor consultor, int codReq, int codUser, IProgress<PasoOperacion> progreso, bool desdeVenta)
    {
        Informar(progreso, ReqVentaTextos.ComprobarRequerimiento, EstadoPaso.EnCurso);

        // 1. Bloqueo de req_almacen con FOR UPDATE
        Dictionary<string, object> requerimiento = ReqVentaConsultas.ObtenerRequerimiento(consultor, codReq, true);
        if (requerimiento == null)
        {
            return FalloDePaso(progreso, ReqVentaTextos.ComprobarRequerimiento, "El requerimiento " + codReq + " no existe.");
        }

        int tipoReq = requerimiento.Valor<int>("tipo_req");
        int estado = requerimiento.Valor<int>("estado");
        DecisionAnulacion decision = ReqVentaReglas.Evaluar(tipoReq, estado);
        bool admitido = desdeVenta ? estado != ReqVentaReglas.Anulado : decision.Accion == AccionAnulacion.AnularConExtorno;
        if (!admitido)
        {
            return FalloDePaso(progreso, ReqVentaTextos.ComprobarRequerimiento, decision.Motivo);
        }

        // 2. Tomar la transferencia original con ObtenerTransferencias bloqueando con FOR UPDATE
        List<Dictionary<string, object>> transferencias = ReqVentaConsultas.ObtenerTransferencias(consultor, codReq, true);
        List<Dictionary<string, object>> vigentesSinExtorno = new List<Dictionary<string, object>>();
        foreach (Dictionary<string, object> t in transferencias)
        {
            bool vigente = desdeVenta ? PorDevolverDeVenta(t) : !t.Valor<bool>("tiene_extorno");
            if (vigente)
            {
                vigentesSinExtorno.Add(t);
            }
        }

        if (vigentesSinExtorno.Count == 0)
        {
            return FalloDePaso(progreso, ReqVentaTextos.ComprobarRequerimiento, "El requerimiento " + codReq + " no tiene una transferencia original que se pueda devolver. Avise a sistemas.");
        }

        if (vigentesSinExtorno.Count > 1)
        {
            return FalloDePaso(progreso, ReqVentaTextos.ComprobarRequerimiento, "El requerimiento " + codReq + " tiene más de una transferencia original sin devolver. Avise a sistemas.");
        }

        int codTransOriginal = vigentesSinExtorno[0].Valor<int>("codTransDir");

        // Leer cabecera completa de la transferencia original
        Dictionary<string, object> originalHeader = consultor.Consultar(
            "SELECT codTransDir, codAlmacenOrigen, codAlmacenDestino, codserie, serie, numerodoc, bruto, montodscto, igv, total, moneda, tipocambio " +
            "FROM transferencia WHERE codTransDir = @id FOR UPDATE",
            new { id = codTransOriginal }).First();
        if (originalHeader == null)
        {
            return FalloDePaso(progreso, ReqVentaTextos.ComprobarRequerimiento, "No se encontró la transferencia original " + codTransOriginal + ". Avise a sistemas.");
        }

        // Leer detalles de la transferencia original
        List<Dictionary<string, object>> lineasOriginal = consultor.Consultar(
            "SELECT codDetalleTransDir, codProducto, codAlmacenOrigen, unidadingresada, codAlmacenDestino, serielote, cantidad, preciounitario, " +
            "subtotal, descuento1, descuento2, descuento3, montodscto, igv, importe, precioreal, valoreal, cantidadpendiente, codProv, PrecioIgv, " +
            "valorpromedio, id_det_req_almacen " +
            "FROM detalletransferencia WHERE codTransDir = @id ORDER BY codDetalleTransDir FOR UPDATE",
            new { id = codTransOriginal }).Get();
        if (lineasOriginal.Count == 0)
        {
            return FalloDePaso(progreso, ReqVentaTextos.ComprobarRequerimiento, "La transferencia original " + codTransOriginal + " no tiene productos. Avise a sistemas.");
        }

        Informar(progreso, ReqVentaTextos.ComprobarRequerimiento, EstadoPaso.Listo);

        int almacenSolicitante = requerimiento.Valor<int>("cod_almacen_solicitante");
        int almacenDespacho = requerimiento.Valor<int>("cod_almacen_despacho");
        int monedaCabecera = originalHeader.Valor<int>("moneda");

        // 3. Bloqueo de productoalmacen y validación de stock con el factor de unidad ANTES de GuardaDetalleSalida
        Informar(progreso, ReqVentaTextos.RevisarStock, EstadoPaso.EnCurso);
        ResultadoAnulacion validacionStock = ValidarYBloquearStock(consultor, lineasOriginal, almacenSolicitante, almacenDespacho, out Dictionary<int, decimal> disponiblesAntes);
        if (!validacionStock.Ok)
        {
            return FalloDePaso(progreso, ReqVentaTextos.RevisarStock, validacionStock.Mensaje);
        }

        Informar(progreso, ReqVentaTextos.RevisarStock, EstadoPaso.Listo);

        // 4. GuardaTransferencia para el extorno (almacenes invertidos: origen=solicitante, destino=despacho)
        // 5. GuardaDetalleTransferencia para cada línea
        Informar(progreso, ReqVentaTextos.CrearExtorno, EstadoPaso.EnCurso);
        int idExtorno = InsertarCabeceraExtorno(consultor, codReq, codTransOriginal, originalHeader, almacenSolicitante, almacenDespacho, codUser);
        if (idExtorno <= 0)
        {
            return FalloDePaso(progreso, ReqVentaTextos.CrearExtorno, "No se pudo crear la devolución (documento de extorno).");
        }

        ResultadoAnulacion resDetExt = InsertarDetallesExtorno(consultor, idExtorno, lineasOriginal, almacenSolicitante, almacenDespacho, codUser);
        if (!resDetExt.Ok)
        {
            return FalloDePaso(progreso, ReqVentaTextos.CrearExtorno, resDetExt.Mensaje);
        }

        Informar(progreso, ReqVentaTextos.CrearExtorno, EstadoPaso.Listo);

        // 6. GuardaNotaSalida y GuardaDetalleSalida
        Informar(progreso, ReqVentaTextos.RegistrarSalida, EstadoPaso.EnCurso);
        int idNotaSalida = InsertarCabeceraNotaSalida(consultor, idExtorno, originalHeader, almacenSolicitante, codUser);
        if (idNotaSalida <= 0)
        {
            return FalloDePaso(progreso, ReqVentaTextos.RegistrarSalida, "No se pudo registrar la salida de la devolución.");
        }

        ResultadoAnulacion resDetSalida = InsertarDetallesNotaSalida(consultor, idNotaSalida, lineasOriginal, almacenSolicitante, codUser, progreso);
        if (!resDetSalida.Ok)
        {
            return FalloDePaso(progreso, ReqVentaTextos.RegistrarSalida, resDetSalida.Mensaje);
        }

        Informar(progreso, ReqVentaTextos.RegistrarSalida, EstadoPaso.Listo);

        // 7. GuardaNotaIngreso y GuardaDetalleIngreso
        Informar(progreso, ReqVentaTextos.RegistrarIngreso, EstadoPaso.EnCurso);
        int idNotaIngreso = InsertarCabeceraNotaIngreso(consultor, idExtorno, originalHeader, almacenDespacho, codUser);
        if (idNotaIngreso <= 0)
        {
            return FalloDePaso(progreso, ReqVentaTextos.RegistrarIngreso, "No se pudo registrar el ingreso de la devolución.");
        }

        ResultadoAnulacion resDetIngreso = InsertarDetallesNotaIngreso(consultor, idNotaIngreso, lineasOriginal, almacenDespacho, monedaCabecera, codUser, progreso);
        if (!resDetIngreso.Ok)
        {
            return FalloDePaso(progreso, ReqVentaTextos.RegistrarIngreso, resDetIngreso.Mensaje);
        }

        Informar(progreso, ReqVentaTextos.RegistrarIngreso, EstadoPaso.Listo);

        // 8. AprobarTransferencia del extorno con verificación de efecto para rollback
        Informar(progreso, ReqVentaTextos.AprobarExtorno, EstadoPaso.EnCurso);
        ResultadoAnulacion resAprobar = AprobarConVerificacion(consultor, idExtorno);
        if (!resAprobar.Ok)
        {
            return FalloDePaso(progreso, ReqVentaTextos.AprobarExtorno, resAprobar.Mensaje);
        }

        Informar(progreso, ReqVentaTextos.AprobarExtorno, EstadoPaso.Listo);

        // 9. Marcar el requerimiento como anulado (12).
        Informar(progreso, ReqVentaTextos.MarcarAnulado, EstadoPaso.EnCurso);
        ResultadoEjecucion marcado = consultor.Ejecutar(
            "UPDATE req_almacen SET estado = 12, fecha_anulo = NOW(), cod_user_anulo = @user WHERE id_req_almacen = @id",
            new { user = codUser, id = codReq });
        if (marcado.FilasAfectadas != 1)
        {
            return FalloDePaso(progreso, ReqVentaTextos.MarcarAnulado, "No se pudo marcar como anulado el requerimiento " + codReq + ".");
        }

        Informar(progreso, ReqVentaTextos.MarcarAnulado, EstadoPaso.Listo);

        // 10. Revisar lo escrito antes de que el llamador confirme.
        Informar(progreso, ReqVentaTextos.Verificar, EstadoPaso.EnCurso);
        ResultadoAnulacion revision = Revisar(consultor, codReq, idExtorno, lineasOriginal, almacenSolicitante, disponiblesAntes);
        if (!revision.Ok)
        {
            return FalloDePaso(progreso, ReqVentaTextos.Verificar, revision.Mensaje);
        }

        Informar(progreso, ReqVentaTextos.Verificar, EstadoPaso.Listo);
        return new ResultadoAnulacion(true, "Requerimiento " + codReq + " anulado con extorno " + idExtorno + ".");
    }

    // Una salida y un ingreso con las mismas líneas y cantidades, el requerimiento anulado y, sin factura, el
    // disponible del almacén solicitante sin quedar negativo por esta anulación.
    private static ResultadoAnulacion Revisar(
        IConsultor consultor,
        int codReq,
        int idExtorno,
        List<Dictionary<string, object>> lineas,
        int almacenSolicitante,
        Dictionary<int, decimal> disponiblesAntes)
    {
        Dictionary<string, object> fila = consultor.Consultar(
            "SELECT 1 AS verifExtorno, " +
            "(SELECT COUNT(*) FROM notasalida WHERE codTransferecia = @ext) AS salidas, " +
            "(SELECT COUNT(*) FROM notaingreso WHERE codTransferencia = @ext) AS ingresos, " +
            "(SELECT COUNT(*) FROM detallenotasalida d JOIN notasalida n ON n.codNotaSalida = d.codNotaSalida WHERE n.codTransferecia = @ext) AS lineasSalida, " +
            "(SELECT COUNT(*) FROM detallenotaingreso d JOIN notaingreso n ON n.codNotaIngreso = d.codNotaIngreso WHERE n.codTransferencia = @ext) AS lineasIngreso, " +
            "(SELECT IFNULL(SUM(d.cantidad), 0) FROM detallenotasalida d JOIN notasalida n ON n.codNotaSalida = d.codNotaSalida WHERE n.codTransferecia = @ext) AS cantidadSalida, " +
            "(SELECT IFNULL(SUM(d.cantidad), 0) FROM detallenotaingreso d JOIN notaingreso n ON n.codNotaIngreso = d.codNotaIngreso WHERE n.codTransferencia = @ext) AS cantidadIngreso, " +
            "(SELECT estado FROM req_almacen WHERE id_req_almacen = @req) AS estadoReq",
            new { ext = idExtorno, req = codReq }).First();
        if (fila == null)
        {
            return Fallo("No se pudo revisar la devolución. Avise a sistemas.");
        }

        decimal cantidad = 0m;
        foreach (Dictionary<string, object> linea in lineas)
        {
            cantidad += linea.Valor<decimal>("cantidad");
        }

        bool cuadra = fila.Valor<int>("salidas") == 1
            && fila.Valor<int>("ingresos") == 1
            && fila.Valor<int>("lineasSalida") == lineas.Count
            && fila.Valor<int>("lineasIngreso") == lineas.Count
            && fila.Valor<decimal>("cantidadSalida") == cantidad
            && fila.Valor<decimal>("cantidadIngreso") == cantidad
            && fila.Valor<int>("estadoReq") == ReqVentaReglas.Anulado;
        if (!cuadra)
        {
            return Fallo("Al revisar, lo registrado no coincide con lo que debía devolverse. Avise a sistemas.");
        }

        if (PedidoFacturado(consultor, codReq))
        {
            return new ResultadoAnulacion(true, string.Empty);
        }

        foreach (KeyValuePair<int, decimal> antes in disponiblesAntes)
        {
            Dictionary<string, object> stock = consultor.Consultar(
                "SELECT stockdisponible FROM productoalmacen WHERE codProducto = @prod AND codAlmacen = @alm",
                new { prod = antes.Key, alm = almacenSolicitante }).First();
            if (stock == null || stock.Valor<decimal>("stockdisponible") < Math.Min(0m, antes.Value))
            {
                return Fallo("Al revisar, " + ReqVentaNombres.Producto(consultor, antes.Key) + " quedaría con stock disponible negativo en " + ReqVentaNombres.Almacen(consultor, almacenSolicitante) + ".");
            }
        }

        return new ResultadoAnulacion(true, string.Empty);
    }

    private static ResultadoAnulacion ValidarYBloquearStock(
        IConsultor consultor,
        List<Dictionary<string, object>> lineas,
        int almacenSolicitante,
        int almacenDespacho,
        out Dictionary<int, decimal> disponiblesAntes)
    {
        disponiblesAntes = new Dictionary<int, decimal>();

        // Ordenamos los productos por (almacen, producto) para evitar interbloqueos
        SortedSet<int> productos = new SortedSet<int>();
        foreach (Dictionary<string, object> linea in lineas)
        {
            productos.Add(linea.Valor<int>("codProducto"));
        }

        // Bloqueamos primero el almacén solicitante (de donde saldrá el extorno); si falta la fila, fallo.
        foreach (int prod in productos)
        {
            Dictionary<string, object> fila = consultor.Consultar(
                "SELECT stockactual, stockdisponible, Unidad FROM productoalmacen WHERE codProducto = @prod AND codAlmacen = @alm FOR UPDATE",
                new { prod = prod, alm = almacenSolicitante }).First();
            if (fila == null)
            {
                return Fallo(ReqVentaNombres.Producto(consultor, prod) + " no tiene stock registrado en " + ReqVentaNombres.Almacen(consultor, almacenSolicitante) + ".");
            }
        }

        // Luego bloqueamos el almacén de despacho; si falta alguna fila, fallo antes de escribir.
        foreach (int prod in productos)
        {
            Dictionary<string, object> fila = consultor.Consultar(
                "SELECT stockactual, stockdisponible, Unidad FROM productoalmacen WHERE codProducto = @prod AND codAlmacen = @alm FOR UPDATE",
                new { prod = prod, alm = almacenDespacho }).First();
            if (fila == null)
            {
                return Fallo(ReqVentaNombres.Producto(consultor, prod) + " no tiene stock registrado en el almacén de despacho (" + ReqVentaNombres.Almacen(consultor, almacenDespacho) + ").");
            }
        }

        Dictionary<int, int> unidadesBase = LeerUnidadesBase(consultor, productos, almacenSolicitante);
        if (unidadesBase == null)
        {
            return Fallo("No se pudo leer la unidad de los productos en " + ReqVentaNombres.Almacen(consultor, almacenSolicitante) + ". Avise a sistemas.");
        }

        Dictionary<int, decimal> requeridos = new Dictionary<int, decimal>();
        foreach (Dictionary<string, object> linea in lineas)
        {
            int prod = linea.Valor<int>("codProducto");
            int unidadIngresada = linea.Valor<int>("unidadingresada");
            decimal cantidad = linea.Valor<decimal>("cantidad");
            decimal factor;
            string errorFactor;
            bool conFactor = TryObtenerFactor(consultor, prod, unidadIngresada, unidadesBase[prod], out factor, out errorFactor);
            if (!conFactor)
            {
                return Fallo(errorFactor);
            }

            decimal cantidadRequerida = cantidad * factor;
            if (requeridos.ContainsKey(prod))
            {
                requeridos[prod] = requeridos[prod] + cantidadRequerida;
            }
            else
            {
                requeridos[prod] = cantidadRequerida;
            }
        }

        // Solo se exige stock actual: un disponible en cero suele ser la reserva de este mismo requerimiento.
        // Un pedido facturado tampoco bloquea (decisión del usuario, 2026-12-23), aunque en ese caso el trigger
        // no repone el disponible y este puede quedar negativo.
        foreach (KeyValuePair<int, decimal> par in requeridos)
        {
            Dictionary<string, object> pa = consultor.Consultar(
                "SELECT stockactual, stockdisponible, Unidad FROM productoalmacen WHERE codProducto = @prod AND codAlmacen = @alm",
                new { prod = par.Key, alm = almacenSolicitante }).First();
            if (pa == null)
            {
                return Fallo(ReqVentaNombres.Producto(consultor, par.Key) + " no tiene stock registrado en " + ReqVentaNombres.Almacen(consultor, almacenSolicitante) + ".");
            }

            object actualObj = pa["stockactual"];
            object disponibleObj = pa["stockdisponible"];
            if (actualObj == null || actualObj == DBNull.Value || disponibleObj == null || disponibleObj == DBNull.Value)
            {
                return Fallo("El stock de " + ReqVentaNombres.Producto(consultor, par.Key) + " en " + ReqVentaNombres.Almacen(consultor, almacenSolicitante) + " está vacío. Avise a sistemas.");
            }

            decimal stockActual = Convert.ToDecimal(actualObj);
            decimal stockDisponible = Convert.ToDecimal(disponibleObj);
            disponiblesAntes[par.Key] = stockDisponible;
            if (stockActual < par.Value)
            {
                return Fallo("Stock insuficiente de " + ReqVentaNombres.Producto(consultor, par.Key) + ": en " + ReqVentaNombres.Almacen(consultor, almacenSolicitante) + " hay " + ReqVentaNombres.Cantidad(stockActual) + " y se necesitan " + ReqVentaNombres.Cantidad(par.Value) + " para la devolución.");
            }
        }

        return new ResultadoAnulacion(true, string.Empty);
    }

    // La misma condición que usa el trigger ActualizaDisponibleAprobarTransferencia para no reponer el disponible.
    private static bool PedidoFacturado(IConsultor consultor, int codReq)
    {
        Dictionary<string, object> fila = consultor.Consultar(
            "SELECT COUNT(*) AS facturas FROM factura_venta f INNER JOIN req_almacen r ON f.codPedido = r.codPedidoVenta " +
            "WHERE r.id_req_almacen = @id",
            new { id = codReq }).First();
        return fila != null && fila.Valor<int>("facturas") > 0;
    }

    private static Dictionary<int, int> LeerUnidadesBase(IConsultor consultor, SortedSet<int> productos, int almacen)
    {
        Dictionary<int, int> bases = new Dictionary<int, int>();
        foreach (int prod in productos)
        {
            Dictionary<string, object> pa = consultor.Consultar(
                "SELECT stockactual, stockdisponible, Unidad FROM productoalmacen WHERE codProducto = @prod AND codAlmacen = @alm",
                new { prod = prod, alm = almacen }).First();
            if (pa == null)
            {
                return null;
            }

            bases[prod] = pa.Valor<int>("Unidad");
        }

        return bases;
    }

    private static bool TryObtenerFactor(
        IConsultor consultor,
        int prod,
        int unidadIngresada,
        int unidadBase,
        out decimal factor,
        out string mensajeError)
    {
        factor = 1m;
        mensajeError = null;
        if (unidadIngresada == unidadBase)
        {
            return true;
        }

        Dictionary<string, object> fRow = consultor.Consultar(
            "SELECT factor FROM unidadequivalente WHERE codProducto = @prod AND codUnidadMedida = @um AND codUndEqui = @base AND compra_venta = 2",
            new { prod = prod, um = unidadIngresada, @base = unidadBase }).First();
        if (fRow == null || fRow["factor"] == null || fRow["factor"] == DBNull.Value)
        {
            mensajeError = ReqVentaNombres.Producto(consultor, prod) + " no tiene configurada la conversión de unidades. Avise a sistemas.";
            factor = 0m;
            return false;
        }

        factor = Convert.ToDecimal(fRow["factor"]);
        return true;
    }

    private static ResultadoAnulacion AprobarConVerificacion(IConsultor consultor, int idExtorno)
    {
        consultor.Ejecutar("CALL AprobarTransferencia(@id)", new { id = idExtorno });

        Dictionary<string, object> estado = consultor.Consultar(
            "SELECT pendiente+0 AS pendiente, EstadoTrnas FROM transferencia WHERE codTransDir = @id FOR UPDATE",
            new { id = idExtorno }).First();
        if (estado == null)
        {
            return Fallo("No se pudo confirmar la aprobación de la devolución. Avise a sistemas.");
        }

        int pendiente = estado.Valor<int>("pendiente");
        int estadoTrnas = estado.Valor<int>("EstadoTrnas");
        if (pendiente != 0 || estadoTrnas != 1)
        {
            return Fallo("No se pudo completar la aprobación de la devolución. Avise a sistemas.");
        }

        return new ResultadoAnulacion(true, string.Empty);
    }

    // Los 6 CALL usan SET @newid con variable de sesión; requieren Allow User Variables normalizada en ConsultorMySql.
    private static int InsertarCabeceraExtorno(
        IConsultor consultor,
        int codReq,
        int codTransOriginal,
        Dictionary<string, object> original,
        int almacenSolicitante,
        int almacenDespacho,
        int codUser)
    {
        string comentario = "Documento de Extornacion para Transf: " + codTransOriginal;
        if (comentario.Length > 110)
        {
            comentario = comentario.Substring(0, 110);
        }

        Dictionary<string, object> res = consultor.Consultar(
            "SET @newid = 0; " +
            "CALL GuardaTransferencia(@codalmaorig, @codtipo, @codalmadest, @moneda, @tipocambio, NOW(), NOW(), '', @comentario, " +
            "@bruto, @montodscto, @igv, @total, 1, 0, NOW(), 0, @codusu, @codserie, @serie, @numdoc, @codreq, @codextornar, @newid); " +
            "SELECT @newid AS newid;",
            new
            {
                codalmaorig = almacenSolicitante,
                codtipo = Constantes.TipoDocExtornacion,
                codalmadest = almacenDespacho,
                moneda = original.Valor<int>("moneda"),
                tipocambio = original.Valor<double>("tipocambio"),
                comentario = comentario,
                bruto = original.Valor<double>("bruto"),
                montodscto = original.Valor<double>("montodscto"),
                igv = original.Valor<double>("igv"),
                total = original.Valor<double>("total"),
                codusu = codUser,
                codserie = original.Valor<int>("codserie"),
                serie = original.Valor<string>("serie"),
                numdoc = original.Valor<string>("numerodoc"),
                codreq = codReq,
                codextornar = codTransOriginal
            }).First();

        if (res == null || res["newid"] == null)
        {
            return 0;
        }

        return Convert.ToInt32(res["newid"]);
    }

    private static ResultadoAnulacion InsertarDetallesExtorno(
        IConsultor consultor,
        int idExtorno,
        List<Dictionary<string, object>> lineasOriginal,
        int almacenSolicitante,
        int almacenDespacho,
        int codUser)
    {
        foreach (Dictionary<string, object> linea in lineasOriginal)
        {
            int prod = linea.Valor<int>("codProducto");
            Dictionary<string, object> res = consultor.Consultar(
                "SET @newid = 0; " +
                "CALL GuardaDetalleTransferencia(@codpro, @codtrans, @codalmaorig, @unidad, @codalmadest, @serielote, @cantidad, " +
                "@precio, @subtotal, @dscto1, @dscto2, @dscto3, @montodscto, @igv, @importe, @precioreal, @valoreal, @codusu, " +
                "@cantp, @codprov, @precioigv, @promedio, 0, @newid); " +
                "SELECT @newid AS newid;",
                new
                {
                    codpro = prod,
                    codtrans = idExtorno,
                    codalmaorig = almacenSolicitante,
                    unidad = linea.Valor<int>("unidadingresada"),
                    codalmadest = almacenDespacho,
                    serielote = linea.Valor<string>("serielote") ?? string.Empty,
                    cantidad = linea.Valor<double>("cantidad"),
                    precio = linea.Valor<double>("preciounitario"),
                    subtotal = linea.Valor<double>("subtotal"),
                    dscto1 = linea.Valor<double>("descuento1"),
                    dscto2 = linea.Valor<double>("descuento2"),
                    dscto3 = linea.Valor<double>("descuento3"),
                    montodscto = linea.Valor<double>("montodscto"),
                    igv = linea.Valor<double>("igv"),
                    importe = linea.Valor<double>("importe"),
                    precioreal = linea.Valor<double>("precioreal"),
                    valoreal = linea.Valor<double>("valoreal"),
                    codusu = codUser,
                    cantp = linea.Valor<double>("cantidadpendiente"),
                    codprov = linea.Valor<int>("codProv"),
                    precioigv = linea.Valor<int>("PrecioIgv") == 1,
                    promedio = linea.Valor<decimal>("valorpromedio")
                }).First();

            if (res == null || res["newid"] == null || Convert.ToInt32(res["newid"]) == 0)
            {
                return Fallo("No se pudo agregar " + ReqVentaNombres.Producto(consultor, prod) + " a la devolución.");
            }
        }

        return new ResultadoAnulacion(true, string.Empty);
    }

    private static int InsertarCabeceraNotaSalida(
        IConsultor consultor,
        int idExtorno,
        Dictionary<string, object> original,
        int almacenSolicitante,
        int codUser)
    {
        Dictionary<string, object> res = consultor.Consultar(
            "SET @newid = 0; " +
            "CALL GuardaNotaSalida(@codSu, @codalma, @codtran, @codtipo, @codserie, @serie, @numdoc, 0, NULL, @moneda, @tipocambio, " +
            "NOW(), '', @bruto, @montodscto, @igv, @total, @total, 1, NULL, NOW(), 0, @codusu, NULL, NULL, NULL, 0, 0, NULL, '', NULL, " +
            "@codextorno, '', 0, @newid); " +
            "SELECT @newid AS newid;",
            new
            {
                codSu = almacenSolicitante,
                codalma = almacenSolicitante,
                codtran = Constantes.TransaccionTransferencia,
                codtipo = Constantes.TipoDocExtornacion,
                codserie = original.Valor<int>("codserie"),
                serie = original.Valor<string>("serie"),
                numdoc = original.Valor<string>("numerodoc"),
                moneda = original.Valor<int>("moneda"),
                tipocambio = original.Valor<double>("tipocambio"),
                bruto = original.Valor<double>("bruto"),
                montodscto = original.Valor<double>("montodscto"),
                igv = original.Valor<double>("igv"),
                total = original.Valor<double>("total"),
                codusu = codUser,
                codextorno = idExtorno
            }).First();

        if (res == null || res["newid"] == null)
        {
            return 0;
        }

        return Convert.ToInt32(res["newid"]);
    }

    private static ResultadoAnulacion InsertarDetallesNotaSalida(
        IConsultor consultor,
        int idNotaSalida,
        List<Dictionary<string, object>> lineasOriginal,
        int almacenSolicitante,
        int codUser,
        IProgress<PasoOperacion> progreso)
    {
        int indice = 0;
        foreach (Dictionary<string, object> linea in lineasOriginal)
        {
            int prod = linea.Valor<int>("codProducto");
            string clave = TransferenciaAtencionTextos.ClaveSalidaProducto(indice++);
            Informar(progreso, clave, EstadoPaso.EnCurso);
            Dictionary<string, object> res = consultor.Consultar(
                "SET @newid = 0; " +
                "CALL GuardaDetalleSalida(@codpro, @codnota, @codalma, 0, 0, 0, @unidad, @serielote, @canti, @precio, @subtotal, " +
                "@dscto1, @dscto2, @dscto3, @montodscto, @igv, @importe, @precioreal, @valoreal, @codusu, 0.0, @cantp, @newid); " +
                "SELECT @newid AS newid;",
                new
                {
                    codpro = prod,
                    codnota = idNotaSalida,
                    codalma = almacenSolicitante,
                    unidad = linea.Valor<int>("unidadingresada"),
                    serielote = "0",
                    canti = linea.Valor<decimal>("cantidad"),
                    precio = linea.Valor<decimal>("preciounitario"),
                    subtotal = linea.Valor<decimal>("subtotal"),
                    dscto1 = linea.Valor<decimal>("descuento1"),
                    dscto2 = linea.Valor<decimal>("descuento2"),
                    dscto3 = linea.Valor<decimal>("descuento3"),
                    montodscto = linea.Valor<decimal>("montodscto"),
                    igv = linea.Valor<decimal>("igv"),
                    importe = linea.Valor<decimal>("importe"),
                    precioreal = linea.Valor<decimal>("precioreal"),
                    valoreal = linea.Valor<decimal>("valoreal"),
                    codusu = codUser,
                    cantp = linea.Valor<decimal>("cantidadpendiente")
                }).First();

            if (res == null || res["newid"] == null || Convert.ToInt32(res["newid"]) == 0)
            {
                return Fallo("No se pudo sacar " + ReqVentaNombres.Producto(consultor, prod) + " de " + ReqVentaNombres.Almacen(consultor, almacenSolicitante) + ". Revise que haya stock.");
            }

            Informar(progreso, clave, EstadoPaso.Listo);
        }

        return new ResultadoAnulacion(true, string.Empty);
    }

    private static int InsertarCabeceraNotaIngreso(
        IConsultor consultor,
        int idExtorno,
        Dictionary<string, object> original,
        int almacenDespacho,
        int codUser)
    {
        Dictionary<string, object> res = consultor.Consultar(
            "SET @newid = 0; " +
            "CALL GuardaNotaIngreso(@codalma, @codtran, @codtipo, @numdoc, 0, NULL, @moneda, @tipocambio, NOW(), '', 0.0, 0.0, 0.0, 0.0, " +
            "@total, @total, 0, 1, NULL, NOW(), 0, @codusu, @codser, @serie, 0, NULL, 0, NULL, '', @codextorno, 0, '', 0, @newid); " +
            "SELECT @newid AS newid;",
            new
            {
                codalma = almacenDespacho,
                codtran = Constantes.TransaccionTransferencia,
                codtipo = Constantes.TipoDocExtornacion,
                numdoc = original.Valor<string>("numerodoc"),
                moneda = original.Valor<int>("moneda"),
                tipocambio = original.Valor<decimal>("tipocambio"),
                total = original.Valor<decimal>("total"),
                codusu = codUser,
                codser = original.Valor<int>("codserie"),
                serie = original.Valor<string>("serie"),
                codextorno = idExtorno
            }).First();

        if (res == null || res["newid"] == null)
        {
            return 0;
        }

        return Convert.ToInt32(res["newid"]);
    }

    private static ResultadoAnulacion InsertarDetallesNotaIngreso(
        IConsultor consultor,
        int idNotaIngreso,
        List<Dictionary<string, object>> lineasOriginal,
        int almacenDespacho,
        int monedaCabecera,
        int codUser,
        IProgress<PasoOperacion> progreso)
    {
        int indice = 0;
        foreach (Dictionary<string, object> linea in lineasOriginal)
        {
            int prod = linea.Valor<int>("codProducto");
            string clave = TransferenciaAtencionTextos.ClaveIngresoProducto(indice++);
            Informar(progreso, clave, EstadoPaso.EnCurso);
            Dictionary<string, object> res = consultor.Consultar(
                "SET @newid = 0; " +
                "CALL GuardaDetalleIngreso(@codpro, @codnota, @codalma, @moneda, @unidad, @serielote, @canti, @precio, @subtotal, " +
                "@dscto1, @dscto2, @dscto3, @montodscto, @igv, 0.0, @importe, @precioreal, @valoreal, NOW(), @codusu, 0.0, 0, 0, 0, @newid); " +
                "SELECT @newid AS newid;",
                new
                {
                    codpro = prod,
                    codnota = idNotaIngreso,
                    codalma = almacenDespacho,
                    moneda = monedaCabecera,
                    unidad = linea.Valor<int>("unidadingresada"),
                    serielote = "0",
                    canti = linea.Valor<decimal>("cantidad"),
                    precio = linea.Valor<decimal>("preciounitario"),
                    subtotal = linea.Valor<decimal>("subtotal"),
                    dscto1 = linea.Valor<decimal>("descuento1"),
                    dscto2 = linea.Valor<decimal>("descuento2"),
                    dscto3 = linea.Valor<decimal>("descuento3"),
                    montodscto = linea.Valor<decimal>("montodscto"),
                    igv = linea.Valor<decimal>("igv"),
                    importe = linea.Valor<decimal>("importe"),
                    precioreal = linea.Valor<decimal>("precioreal"),
                    valoreal = linea.Valor<decimal>("valoreal"),
                    codusu = codUser
                }).First();

            if (res == null || res["newid"] == null || Convert.ToInt32(res["newid"]) == 0)
            {
                return Fallo("No se pudo ingresar " + ReqVentaNombres.Producto(consultor, prod) + " a " + ReqVentaNombres.Almacen(consultor, almacenDespacho) + ".");
            }

            Informar(progreso, clave, EstadoPaso.Listo);
        }

        return new ResultadoAnulacion(true, string.Empty);
    }

    // Informa el paso con el texto del catálogo; sin progreso no hace nada.
    private static void Informar(IProgress<PasoOperacion> progreso, string clave, EstadoPaso estado, string detalle = null)
    {
        if (progreso == null)
        {
            return;
        }

        progreso.Report(ReqVentaTextos.Paso(clave, estado, detalle));
    }

    // Deja el paso en Error con el motivo y devuelve el fallo para salir de la fase.
    private static ResultadoAnulacion FalloDePaso(IProgress<PasoOperacion> progreso, string clave, string mensaje)
    {
        Informar(progreso, clave, EstadoPaso.Error, mensaje);
        return Fallo(mensaje);
    }

    private static string MensajeConCausa(Exception ex)
    {
        List<string> partes = new List<string>();
        Exception actual = ex;
        while (actual != null)
        {
            partes.Add(actual.GetType().Name + ": " + actual.Message);
            actual = actual.InnerException;
        }

        return string.Join(" <- ", partes.ToArray());
    }

    private static ResultadoAnulacion Fallo(string mensaje)
    {
        return new ResultadoAnulacion(false, mensaje);
    }
}
