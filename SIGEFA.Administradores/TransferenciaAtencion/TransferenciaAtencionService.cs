using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using MySql.Data.MySqlClient;
using SIGEFA.Administradores.ReqVenta;
using SIGEFA.Conexion;

namespace SIGEFA.Administradores.TransferenciaAtencion;

// Aceptar y rechazar una transferencia entre almacenes, cada una en UNA sola transacción explícita.
//
// Reglas (ODD transferencia-aceptar-escudo):
//  S1  todo se confirma junto o se revierte junto: nota de salida, nota de ingreso, aprobación,
//      quién atendió y requerimiento.
//  S2  la fila de la transferencia se bloquea con SELECT ... FOR UPDATE y se vuelve a leer el estado
//      dentro de la transacción: si ya no está pendiente se aborta sin escribir nada.
//  S3  si la transferencia ya tiene nota de salida o de ingreso no se crea otra; además, si existe la
//      columna codTransferenciaUnica (migración de Laravel), cada nota la llena y su índice único
//      impide un segundo registro aunque dos personas lleguen a la vez.
//  S5  el error se informa tal cual (número, SqlState y mensaje de MySQL), sin cuadros de diálogo sueltos.
//
// No hay estado compartido: todo vive en variables locales de cada llamada, así que dos llamadas
// simultáneas no se pisan.
public static class TransferenciaAtencionService
{
    private const string ColumnaUnica = "codTransferenciaUnica";
    private const int ErrorMySqlClaveDuplicada = 1062;

    // Error de negocio (estado inválido, falta de stock): se informa tal cual y revierte la transacción.
    private sealed class AtencionRechazadaException : Exception
    {
        public AtencionRechazadaException(string mensaje)
            : base(mensaje)
        {
        }
    }

    private sealed class EstadoTransferencia
    {
        public bool Existe;
        public bool Pendiente;
        public bool Activa;
        public string Atendio;
        public string FechaAtencion;
    }

    // Lleva el avance de los pasos para el diálogo. Si algo falla, los pasos ya "listos" se muestran de
    // nuevo en Pendiente porque la transacción los revirtió.
    private sealed class Avance
    {
        private readonly IProgress<PasoOperacion> _progreso;
        private readonly IReadOnlyList<PasoOperacion> _catalogo;
        private readonly List<string> _hechos = new List<string>();
        private readonly Dictionary<string, Stopwatch> _relojes = new Dictionary<string, Stopwatch>();
        private readonly Dictionary<string, double> _segundos = new Dictionary<string, double>();
        private string _actual;

        public Avance(IProgress<PasoOperacion> progreso, IReadOnlyList<PasoOperacion> catalogo)
        {
            _progreso = progreso;
            _catalogo = catalogo;
        }

        public void Iniciar(string clave)
        {
            _actual = clave;
            _relojes[clave] = Stopwatch.StartNew();
            Informar(clave, EstadoPaso.EnCurso, null);
        }

        public void Terminar(string clave)
        {
            _hechos.Add(clave);
            Detener(clave);
            Informar(clave, EstadoPaso.Listo, null);
        }

        public void Fallar(string detalle)
        {
            foreach (string clave in _hechos)
            {
                Informar(clave, EstadoPaso.Pendiente, "Se revirtió: no quedó guardado.");
            }

            if (_actual != null)
            {
                Detener(_actual);
                Informar(_actual, EstadoPaso.Error, detalle);
            }
        }

        // Guarda cuánto tardó el paso; los pasos revertidos conservan su tiempo para que se vea cuánto costó cada uno.
        private void Detener(string clave)
        {
            Stopwatch reloj;
            if (_relojes.TryGetValue(clave, out reloj))
            {
                reloj.Stop();
                _segundos[clave] = reloj.Elapsed.TotalSeconds;
            }
        }

        private void Informar(string clave, EstadoPaso estado, string detalle)
        {
            if (_progreso == null)
            {
                return;
            }

            string texto = clave;
            foreach (PasoOperacion paso in _catalogo)
            {
                if (paso.Clave == clave)
                {
                    texto = paso.Texto;
                }
            }

            double segundos;
            double? duracion = _segundos.TryGetValue(clave, out segundos) ? segundos : (double?)null;
            _progreso.Report(new PasoOperacion(clave, texto, estado, detalle, duracion));
        }
    }

    // Acepta contra la base configurada. Corre dentro del Task.Run del diálogo.
    public static ResultadoOperacion Aceptar(DatosAceptacionTransferencia datos, IProgress<PasoOperacion> progreso)
    {
        return AceptarEn(Db.Transaccion<ResultadoOperacion>, datos, progreso, ReqVentaRegistroErrores.Registrar);
    }

    // Rechaza contra la base configurada. Corre dentro del Task.Run del diálogo.
    public static ResultadoOperacion Rechazar(DatosRechazoTransferencia datos, IProgress<PasoOperacion> progreso)
    {
        return RechazarEn(Db.Transaccion<ResultadoOperacion>, datos, progreso, ReqVentaRegistroErrores.Registrar);
    }

    // Núcleo con el ejecutor de transacción inyectado (pruebas). El ejecutor debe confirmar si la acción
    // termina y revertir si lanza, igual que Db.Transaccion.
    public static ResultadoOperacion AceptarEn(
        Func<Func<IConsultor, ResultadoOperacion>, ResultadoOperacion> transaccion,
        DatosAceptacionTransferencia datos,
        IProgress<PasoOperacion> progreso,
        Action<string> registrar = null)
    {
        var avance = new Avance(progreso, TransferenciaAtencionTextos.PasosAceptacion(datos));
        try
        {
            ResultadoOperacion hecho = transaccion(tx => AceptarDentro(tx, datos, avance));
            avance.Terminar(TransferenciaAtencionTextos.Confirmar);
            return new ResultadoOperacion(true, hecho.Mensaje);
        }
        catch (Exception ex)
        {
            return Fallo(avance, registrar, "Aceptar transferencia", datos == null ? 0 : datos.CodTransferencia, datos == null ? 0 : datos.CodUsuarioAtiende, ex);
        }
    }

    public static ResultadoOperacion RechazarEn(
        Func<Func<IConsultor, ResultadoOperacion>, ResultadoOperacion> transaccion,
        DatosRechazoTransferencia datos,
        IProgress<PasoOperacion> progreso,
        Action<string> registrar = null)
    {
        var avance = new Avance(progreso, TransferenciaAtencionTextos.PasosRechazo());
        try
        {
            ResultadoOperacion hecho = transaccion(tx => RechazarDentro(tx, datos, avance));
            avance.Terminar(TransferenciaAtencionTextos.Confirmar);
            return new ResultadoOperacion(true, hecho.Mensaje);
        }
        catch (Exception ex)
        {
            return Fallo(avance, registrar, "Rechazar transferencia", datos == null ? 0 : datos.CodTransferencia, datos == null ? 0 : datos.CodUsuarioAtiende, ex);
        }
    }

    // ---------------------------------------------------------------- aceptar

    private static ResultadoOperacion AceptarDentro(IConsultor tx, DatosAceptacionTransferencia datos, Avance avance)
    {
        if (datos == null)
        {
            throw new AtencionRechazadaException("No se recibieron los datos de la transferencia.");
        }

        avance.Iniciar(TransferenciaAtencionTextos.Comprobar);
        ValidarDatos(datos);
        BloquearYValidarPendiente(tx, datos.CodTransferencia);
        ValidarSinNotas(tx, datos.CodTransferencia);
        bool usaColumnaUnica = ExisteColumnaUnica(tx, "notasalida") && ExisteColumnaUnica(tx, "notaingreso");
        avance.Terminar(TransferenciaAtencionTextos.Comprobar);

        avance.Iniciar(TransferenciaAtencionTextos.RegistrarSalida);
        int codSalida = RegistrarSalida(tx, datos, usaColumnaUnica, avance);
        avance.Terminar(TransferenciaAtencionTextos.RegistrarSalida);

        avance.Iniciar(TransferenciaAtencionTextos.RegistrarIngreso);
        int codIngreso = RegistrarIngreso(tx, datos, usaColumnaUnica, avance);
        avance.Terminar(TransferenciaAtencionTextos.RegistrarIngreso);

        avance.Iniciar(TransferenciaAtencionTextos.Aprobar);
        tx.Ejecutar("CALL AprobarTransferencia(@codTrans)", Parametros("codTrans", datos.CodTransferencia));
        tx.Ejecutar(
            "CALL AgregarUsuarioAtendioTransferencia(@codTrans, @codUser)",
            Parametros("codTrans", datos.CodTransferencia, "codUser", datos.CodUsuarioAtiende));
        avance.Terminar(TransferenciaAtencionTextos.Aprobar);

        avance.Iniciar(TransferenciaAtencionTextos.ActualizarRequerimiento);
        if (datos.CodRequerimientoAlmacen > 0)
        {
            tx.Ejecutar(
                "CALL ActualizaCantidadPendienteAprobadaReqAlmacen(@codReq, 1)",
                Parametros("codReq", datos.CodRequerimientoAlmacen));
        }

        avance.Terminar(TransferenciaAtencionTextos.ActualizarRequerimiento);

        avance.Iniciar(TransferenciaAtencionTextos.Verificar);
        VerificarRegistro(tx, datos);
        avance.Terminar(TransferenciaAtencionTextos.Verificar);

        avance.Iniciar(TransferenciaAtencionTextos.Confirmar);
        return new ResultadoOperacion(
            true,
            "Transferencia aceptada. Se registraron la nota de salida " + codSalida + " y la nota de ingreso " + codIngreso + ".");
    }

    // Verificación con SQL plano, dentro de la misma transacción (lee lo que esta conexión acaba de escribir):
    // exactamente 1 nota de salida y 1 de ingreso para la transferencia, con tantas líneas y la misma cantidad
    // que la transferencia y que lo que mostraba la pantalla, y la transferencia ya marcada como atendida.
    // Si algo no cuadra se lanza el error y la transacción se revierte: no queda nada guardado.
    private static void VerificarRegistro(IConsultor tx, DatosAceptacionTransferencia datos)
    {
        Dictionary<string, object> fila = tx.Consultar(VerificacionSql, Parametros("codTrans", datos.CodTransferencia)).First();
        var problemas = new List<string>();
        int lineas = datos.Lineas.Count;
        double cantidad = datos.Lineas.Sum(linea => linea.Cantidad);

        Exigir(problemas, Entero(fila, "salidas") == 1, "notas de salida: " + Entero(fila, "salidas") + " (debe haber 1)");
        Exigir(problemas, Entero(fila, "ingresos") == 1, "notas de ingreso: " + Entero(fila, "ingresos") + " (debe haber 1)");
        Exigir(problemas, Entero(fila, "lineasTransferencia") == lineas, "productos de la transferencia: " + Entero(fila, "lineasTransferencia") + " (la pantalla tiene " + lineas + ")");
        Exigir(problemas, Entero(fila, "lineasSalida") == lineas, "productos en la salida: " + Entero(fila, "lineasSalida") + " (deben ser " + lineas + ")");
        Exigir(problemas, Entero(fila, "lineasIngreso") == lineas, "productos en el ingreso: " + Entero(fila, "lineasIngreso") + " (deben ser " + lineas + ")");
        Exigir(problemas, Cerca(Decimal(fila, "cantidadTransferencia"), cantidad), "cantidad de la transferencia: " + Decimal(fila, "cantidadTransferencia") + " (la pantalla tiene " + cantidad + ")");
        Exigir(problemas, Cerca(Decimal(fila, "cantidadSalida"), cantidad), "cantidad de la salida: " + Decimal(fila, "cantidadSalida") + " (debe ser " + cantidad + ")");
        Exigir(problemas, Cerca(Decimal(fila, "cantidadIngreso"), cantidad), "cantidad del ingreso: " + Decimal(fila, "cantidadIngreso") + " (debe ser " + cantidad + ")");
        Exigir(problemas, Entero(fila, "pendiente") == 0 && Entero(fila, "activa") == 1, "la transferencia no quedó aprobada");
        Exigir(problemas, Entero(fila, "atendio") == datos.CodUsuarioAtiende, "no quedó registrado quién la atendió");

        if (problemas.Count > 0)
        {
            throw new AtencionRechazadaException("La verificación final no cuadró: " + string.Join("; ", problemas) + ".");
        }
    }

    // El mismo SQL sirve para revisar a mano cualquier transferencia: tools/transferencias/verificar-transferencia.sql.
    private const string VerificacionSql =
        "SELECT " +
        "(SELECT COUNT(*) FROM notasalida WHERE codTransferecia = @codTrans) AS salidas, " +
        "(SELECT COUNT(*) FROM notaingreso WHERE codTransferencia = @codTrans) AS ingresos, " +
        "(SELECT COUNT(*) FROM detalletransferencia WHERE codTransDir = @codTrans) AS lineasTransferencia, " +
        "(SELECT COUNT(*) FROM detallenotasalida d JOIN notasalida n ON n.codNotaSalida = d.codNotaSalida WHERE n.codTransferecia = @codTrans) AS lineasSalida, " +
        "(SELECT COUNT(*) FROM detallenotaingreso d JOIN notaingreso n ON n.codNotaIngreso = d.codNotaIngreso WHERE n.codTransferencia = @codTrans) AS lineasIngreso, " +
        "(SELECT IFNULL(SUM(cantidad), 0) FROM detalletransferencia WHERE codTransDir = @codTrans) AS cantidadTransferencia, " +
        "(SELECT IFNULL(SUM(d.cantidad), 0) FROM detallenotasalida d JOIN notasalida n ON n.codNotaSalida = d.codNotaSalida WHERE n.codTransferecia = @codTrans) AS cantidadSalida, " +
        "(SELECT IFNULL(SUM(d.cantidad), 0) FROM detallenotaingreso d JOIN notaingreso n ON n.codNotaIngreso = d.codNotaIngreso WHERE n.codTransferencia = @codTrans) AS cantidadIngreso, " +
        "(SELECT pendiente + 0 FROM transferencia WHERE codTransDir = @codTrans) AS pendiente, " +
        "(SELECT estado + 0 FROM transferencia WHERE codTransDir = @codTrans) AS activa, " +
        "(SELECT userAtendio FROM transferencia WHERE codTransDir = @codTrans) AS atendio";

    private static void Exigir(List<string> problemas, bool cuadra, string mensaje)
    {
        if (!cuadra)
        {
            problemas.Add(mensaje);
        }
    }

    private static bool Cerca(double a, double b)
    {
        return Math.Abs(a - b) < 0.0005;
    }

    private static double Decimal(Dictionary<string, object> fila, string clave)
    {
        object valor;
        if (fila == null || !fila.TryGetValue(clave, out valor) || valor == null || valor == DBNull.Value)
        {
            return 0;
        }

        return Convert.ToDouble(valor);
    }

    private static void ValidarDatos(DatosAceptacionTransferencia datos)
    {
        if (datos.CodTransferencia <= 0)
        {
            throw new AtencionRechazadaException("La transferencia no tiene código.");
        }

        if (datos.CodUsuarioAtiende <= 0)
        {
            throw new AtencionRechazadaException("No se supo quién autoriza la aceptación.");
        }

        if (datos.Lineas.Count == 0)
        {
            throw new AtencionRechazadaException("La transferencia no tiene productos para aceptar.");
        }
    }

    // S2: bloquea la fila y vuelve a leer el estado dentro de la transacción.
    private static void BloquearYValidarPendiente(IConsultor tx, int codTransferencia)
    {
        EstadoTransferencia estado = LeerEstadoBloqueado(tx, codTransferencia);
        if (!estado.Existe)
        {
            throw new AtencionRechazadaException("La transferencia " + codTransferencia + " no existe.");
        }

        if (!estado.Activa)
        {
            throw new AtencionRechazadaException("Esta transferencia ya fue rechazada. No se puede aceptar.");
        }

        if (!estado.Pendiente)
        {
            throw new AtencionRechazadaException(DescribirYaAtendida(estado));
        }
    }

    private static string DescribirYaAtendida(EstadoTransferencia estado)
    {
        string quien = string.IsNullOrEmpty(estado.Atendio) ? string.Empty : " por " + estado.Atendio;
        string cuando = string.IsNullOrEmpty(estado.FechaAtencion) ? string.Empty : " el " + estado.FechaAtencion;
        return "Esta transferencia ya fue atendida" + quien + cuando + ".";
    }

    private static EstadoTransferencia LeerEstadoBloqueado(IConsultor tx, int codTransferencia)
    {
        Dictionary<string, object> fila = tx.Consultar(
            "SELECT t.pendiente + 0 AS pendiente, t.estado + 0 AS estado, u.usuario AS atendio, " +
            "DATE_FORMAT(t.fechaAtencion, '%d/%m/%Y %H:%i') AS fechaAtencion " +
            "FROM transferencia t LEFT JOIN usuario u ON u.codUsuario = t.userAtendio " +
            "WHERE t.codTransDir = @codTrans FOR UPDATE",
            Parametros("codTrans", codTransferencia)).First();
        var estado = new EstadoTransferencia();
        if (fila == null)
        {
            return estado;
        }

        estado.Existe = true;
        estado.Pendiente = Entero(fila, "pendiente") == 1;
        estado.Activa = Entero(fila, "estado") == 1;
        estado.Atendio = Texto(fila, "atendio");
        estado.FechaAtencion = Texto(fila, "fechaAtencion");
        return estado;
    }

    // S3: una transferencia genera exactamente una salida y un ingreso. Si ya hay notas (por ejemplo, una
    // salida huérfana de un intento viejo) no se crea otra: hay que revisarla.
    private static void ValidarSinNotas(IConsultor tx, int codTransferencia)
    {
        int salidas = Contar(tx, "SELECT COUNT(*) AS n FROM notasalida WHERE codTransferecia = @codTrans", codTransferencia);
        if (salidas > 0)
        {
            throw new AtencionRechazadaException(
                "Esta transferencia ya tiene " + salidas + " nota(s) de salida registrada(s). No se creará otra; avise a sistemas para revisarla.");
        }

        int ingresos = Contar(tx, "SELECT COUNT(*) AS n FROM notaingreso WHERE codTransferencia = @codTrans", codTransferencia);
        if (ingresos > 0)
        {
            throw new AtencionRechazadaException(
                "Esta transferencia ya tiene " + ingresos + " nota(s) de ingreso registrada(s). No se creará otra; avise a sistemas para revisarla.");
        }
    }

    private static bool ExisteColumnaUnica(IConsultor tx, string tabla)
    {
        Dictionary<string, object> fila = tx.Consultar(
            "SELECT COUNT(*) AS n FROM information_schema.columns " +
            "WHERE table_schema = DATABASE() AND table_name = @tabla AND column_name = @columna",
            Parametros("tabla", tabla, "columna", ColumnaUnica)).First();
        return Entero(fila, "n") > 0;
    }

    private static int RegistrarSalida(IConsultor tx, DatosAceptacionTransferencia datos, bool usaColumnaUnica, Avance avance)
    {
        DateTime fecha = datos.Fecha.Date;
        Dictionary<string, object> fila = tx.Consultar(
            "SET @newid = 0; " +
            "CALL GuardaNotaSalida(@codSu, @almOrig, @codTran, @codTipoDoc, @codSerie, @serie, @numDoc, 0, NULL, " +
            "@moneda, 0, @fecha, @comentario, @bruto, 0, 0, @total, @total, 1, NULL, @fecha, 0, @codUser, NULL, NULL, NULL, " +
            "0, 0, NULL, NULL, NULL, @codTrans, NULL, 0, @newid); " +
            "SELECT @newid AS newid;",
            Parametros(
                "codSu", datos.CodSucursal,
                "almOrig", datos.AlmacenOrigen,
                "codTran", datos.CodTransaccion,
                "codTipoDoc", datos.CodTipoDocumento,
                "codSerie", datos.CodSerie,
                "serie", datos.Serie,
                "numDoc", datos.NumeroDocumento,
                "moneda", datos.Moneda,
                "fecha", fecha,
                "comentario", Recortar(datos.Comentario, 60),
                "bruto", datos.MontoBruto,
                "total", datos.Total,
                "codUser", datos.CodUsuarioTransferencia,
                "codTrans", datos.CodTransferencia)).First();
        int codNota = Entero(fila, "newid");
        if (codNota <= 0)
        {
            throw new AtencionRechazadaException("No se pudo registrar la nota de salida de la transferencia.");
        }

        for (int i = 0; i < datos.Lineas.Count; i++)
        {
            string clave = TransferenciaAtencionTextos.ClaveSalidaProducto(i);
            avance.Iniciar(clave);
            GuardarDetalleSalida(tx, datos, codNota, datos.Lineas[i]);
            avance.Terminar(clave);
        }

        MarcarUnica(tx, usaColumnaUnica, "notasalida", "codNotaSalida", codNota, datos.CodTransferencia);
        return codNota;
    }

    private static void GuardarDetalleSalida(IConsultor tx, DatosAceptacionTransferencia datos, int codNota, LineaTransferencia linea)
    {
        Dictionary<string, object> fila = tx.Consultar(
            "SET @newid = 0; " +
            "CALL GuardaDetalleSalida(@codProd, @codNota, @almOrig, 0, 0, 0, @und, @serieLote, @cant, @precio, @subtotal, " +
            "@dscto1, @dscto2, @dscto3, 0, @igv, @importe, @precioReal, @valoReal, @codUser, 0, 0, @newid); " +
            "SELECT @newid AS newid;",
            Parametros(
                "codProd", linea.CodProducto,
                "codNota", codNota,
                "almOrig", datos.AlmacenOrigen,
                "und", linea.CodUnidad,
                "serieLote", linea.SerieLote ?? "0",
                "cant", linea.Cantidad,
                "precio", linea.PrecioUnitario,
                "subtotal", linea.Subtotal,
                "dscto1", linea.Descuento1,
                "dscto2", linea.Descuento2,
                "dscto3", linea.Descuento3,
                "igv", linea.Igv,
                "importe", linea.ImporteVenta,
                "precioReal", linea.PrecioReal,
                "valoReal", linea.ValoReal,
                "codUser", datos.CodUsuarioSesion)).First();
        if (Entero(fila, "newid") == 0)
        {
            throw new AtencionRechazadaException("No hay stock suficiente del producto código: " + linea.CodProducto);
        }
    }

    private static int RegistrarIngreso(IConsultor tx, DatosAceptacionTransferencia datos, bool usaColumnaUnica, Avance avance)
    {
        DateTime fecha = datos.Fecha.Date;

        // El monto bruto de la nota de ingreso va en cero como en el legacy (allá se asigna por error a la
        // nota de salida); corregirlo cambia montos contables y se decide aparte.
        Dictionary<string, object> fila = tx.Consultar(
            "SET @newid = 0; " +
            "CALL GuardaNotaIngreso(@almDest, @codTran, @codTipoDoc, @numDoc, 0, NULL, 1, 0, @fecha, @comentario, " +
            "0, 0, 0, 0, @total, @total, 0, 1, NULL, @fecha, 0, @codUser, @codSerie, @serie, " +
            "0, 0, 0, NULL, NULL, @codTrans, 0, NULL, 0, @newid); " +
            "SELECT @newid AS newid;",
            Parametros(
                "almDest", datos.AlmacenDestino,
                "codTran", datos.CodTransaccion,
                "codTipoDoc", datos.CodTipoDocumento,
                "numDoc", datos.NumeroDocumento,
                "fecha", fecha,
                "comentario", Recortar(datos.Comentario, 60),
                "total", datos.Total,
                "codUser", datos.CodUsuarioTransferencia,
                "codSerie", datos.CodSerie,
                "serie", datos.Serie,
                "codTrans", datos.CodTransferencia)).First();
        int codNota = Entero(fila, "newid");
        if (codNota <= 0)
        {
            throw new AtencionRechazadaException("No se pudo registrar la nota de ingreso de la transferencia.");
        }

        for (int i = 0; i < datos.Lineas.Count; i++)
        {
            string clave = TransferenciaAtencionTextos.ClaveIngresoProducto(i);
            avance.Iniciar(clave);
            GuardarDetalleIngreso(tx, datos, codNota, datos.Lineas[i]);
            avance.Terminar(clave);
        }

        MarcarUnica(tx, usaColumnaUnica, "notaingreso", "codNotaIngreso", codNota, datos.CodTransferencia);
        return codNota;
    }

    // Montos como añadedetalleNI del legacy: IGV fijo de 18 % sobre precio/1.18, importe y subtotal = precio
    // por cantidad, precio real = precio unitario y valor real = el de la línea de la transferencia.
    private static void GuardarDetalleIngreso(IConsultor tx, DatosAceptacionTransferencia datos, int codNota, LineaTransferencia linea)
    {
        double importe = linea.PrecioUnitario * linea.Cantidad;
        double igv = (linea.PrecioUnitario / 1.18) * 0.18;
        Dictionary<string, object> fila = tx.Consultar(
            "SET @newid = 0; " +
            "CALL GuardaDetalleIngreso(@codProd, @codNota, @almDest, 0, @und, @serieLote, @cant, @precio, @subtotal, " +
            "@dscto1, @dscto2, @dscto3, 0, @igv, 0, @importe, @precioReal, @valoReal, @fecha, @codUser, 0, 0, 0, 0, @newid); " +
            "SELECT @newid AS newid;",
            Parametros(
                "codProd", linea.CodProducto,
                "codNota", codNota,
                "almDest", datos.AlmacenDestino,
                "und", linea.CodUnidad,
                "serieLote", linea.SerieLote ?? "0",
                "cant", linea.Cantidad,
                "precio", linea.PrecioUnitario,
                "subtotal", importe,
                "dscto1", linea.Descuento1,
                "dscto2", linea.Descuento2,
                "dscto3", linea.Descuento3,
                "igv", igv,
                "importe", importe,
                "precioReal", linea.PrecioUnitario,
                "valoReal", linea.ValoReal,
                "fecha", datos.Fecha,
                "codUser", datos.CodUsuarioSesion)).First();
        if (Entero(fila, "newid") == 0)
        {
            throw new AtencionRechazadaException("No se pudo guardar el producto " + linea.CodProducto + " en la nota de ingreso.");
        }
    }

    // S3: la columna única cierra la puerta en la base de datos. El segundo intento para la misma
    // transferencia da el error 1062 y revierte todo.
    private static void MarcarUnica(IConsultor tx, bool usaColumnaUnica, string tabla, string clave, int codNota, int codTransferencia)
    {
        if (!usaColumnaUnica)
        {
            return;
        }

        tx.Ejecutar(
            "UPDATE " + tabla + " SET " + ColumnaUnica + " = @codTrans WHERE " + clave + " = @codNota",
            Parametros("codTrans", codTransferencia, "codNota", codNota));
    }

    // ---------------------------------------------------------------- rechazar

    private static ResultadoOperacion RechazarDentro(IConsultor tx, DatosRechazoTransferencia datos, Avance avance)
    {
        if (datos == null)
        {
            throw new AtencionRechazadaException("No se recibieron los datos de la transferencia.");
        }

        avance.Iniciar(TransferenciaAtencionTextos.Comprobar);
        if (datos.CodTransferencia <= 0)
        {
            throw new AtencionRechazadaException("La transferencia no tiene código.");
        }

        if (datos.CodUsuarioAtiende <= 0)
        {
            throw new AtencionRechazadaException("No se supo quién autoriza el rechazo.");
        }

        if (string.IsNullOrWhiteSpace(datos.Motivo))
        {
            throw new AtencionRechazadaException("Describa el motivo del rechazo.");
        }

        BloquearYValidarPendienteParaRechazo(tx, datos.CodTransferencia);
        avance.Terminar(TransferenciaAtencionTextos.Comprobar);

        avance.Iniciar(TransferenciaAtencionTextos.RegistrarRechazo);
        tx.Ejecutar(
            "CALL RechazarTransferencia(@codTrans, @motivo)",
            Parametros("codTrans", datos.CodTransferencia, "motivo", datos.Motivo));
        tx.Ejecutar(
            "CALL AgregarUsuarioAtendioTransferencia(@codTrans, @codUser)",
            Parametros("codTrans", datos.CodTransferencia, "codUser", datos.CodUsuarioAtiende));
        avance.Terminar(TransferenciaAtencionTextos.RegistrarRechazo);

        avance.Iniciar(TransferenciaAtencionTextos.ActualizarRequerimiento);
        if (datos.CodRequerimientoAlmacen > 0)
        {
            tx.Ejecutar(
                "CALL ActualizaCantidadPendienteReqAlmacen(@codReq)",
                Parametros("codReq", datos.CodRequerimientoAlmacen));
        }

        avance.Terminar(TransferenciaAtencionTextos.ActualizarRequerimiento);

        avance.Iniciar(TransferenciaAtencionTextos.Confirmar);
        return new ResultadoOperacion(true, "Transferencia rechazada.");
    }

    // Rechazar solo tiene sentido sobre una transferencia pendiente y activa.
    private static void BloquearYValidarPendienteParaRechazo(IConsultor tx, int codTransferencia)
    {
        EstadoTransferencia estado = LeerEstadoBloqueado(tx, codTransferencia);
        if (!estado.Existe)
        {
            throw new AtencionRechazadaException("La transferencia " + codTransferencia + " no existe.");
        }

        if (!estado.Activa)
        {
            throw new AtencionRechazadaException("Esta transferencia ya fue rechazada.");
        }

        if (!estado.Pendiente)
        {
            throw new AtencionRechazadaException(DescribirYaAtendida(estado));
        }
    }

    // ---------------------------------------------------------------- errores

    private static ResultadoOperacion Fallo(
        Avance avance, Action<string> registrar, string accion, int codTransferencia, int codUsuario, Exception ex)
    {
        string mensaje = Describir(accion, ex);
        avance.Fallar(mensaje);
        Registrar(registrar, accion, codTransferencia, codUsuario, mensaje);
        return new ResultadoOperacion(false, mensaje);
    }

    // Texto para el usuario: un error de negocio va tal cual; uno técnico va con su causa exacta.
    private static string Describir(string accion, Exception ex)
    {
        if (ex is AtencionRechazadaException)
        {
            string motivo = ex.Message.TrimEnd();
            string conPunto = motivo.EndsWith(".", StringComparison.Ordinal) ? motivo : motivo + ".";
            return conPunto + " No se guardó nada.";
        }

        var mysql = ex as MySqlException;
        if (mysql != null)
        {
            return DescribirCodigo(accion, mysql.Message, mysql.Number, mysql.SqlState);
        }

        return "No se pudo completar la operación (" + accion + "). No se guardó nada: se revirtió todo.\n\n" +
               "Detalle técnico: " + ex.GetType().Name + ": " + ex.Message;
    }

    // Separado de Describir para poder probarlo sin construir un MySqlException.
    public static string DescribirCodigo(string accion, string mensaje, int numero, string sqlState)
    {
        string tecnico = "Detalle técnico: MySQL " + numero + " (SqlState " + sqlState + "): " + mensaje;
        bool esLaColumnaUnica = mensaje != null && (mensaje.Contains(ColumnaUnica) || mensaje.Contains("cod_transferencia_unica"));
        if (numero == ErrorMySqlClaveDuplicada && esLaColumnaUnica)
        {
            return "Esta transferencia ya tiene sus notas registradas: otra persona (u otra ventana) la aceptó al mismo tiempo. " +
                   "No se guardó nada de esta operación.\n\n" + tecnico;
        }

        return "No se pudo completar la operación (" + accion + "). No se guardó nada: se revirtió todo.\n\n" + tecnico;
    }

    private static void Registrar(Action<string> registrar, string accion, int codTransferencia, int codUsuario, string mensaje)
    {
        if (registrar == null)
        {
            return;
        }

        try
        {
            registrar(accion + " | Transferencia: " + codTransferencia + " | Usuario: código " + codUsuario + " | " + mensaje);
        }
        catch
        {
            // Un registrador defectuoso no debe ocultar el resultado.
        }
    }

    // ---------------------------------------------------------------- utilidades

    private static int Contar(IConsultor tx, string sql, int codTransferencia)
    {
        return Entero(tx.Consultar(sql, Parametros("codTrans", codTransferencia)).First(), "n");
    }

    private static int Entero(Dictionary<string, object> fila, string clave)
    {
        if (fila == null)
        {
            return 0;
        }

        object valor;
        if (!fila.TryGetValue(clave, out valor) || valor == null || valor == DBNull.Value)
        {
            return 0;
        }

        try
        {
            return Convert.ToInt32(valor);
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
