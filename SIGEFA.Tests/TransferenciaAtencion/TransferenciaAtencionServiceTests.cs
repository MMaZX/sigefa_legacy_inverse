using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SIGEFA.Administradores.ReqVenta;
using SIGEFA.Administradores.TransferenciaAtencion;
using SIGEFA.Conexion;
using Xunit;

namespace SIGEFA.Tests.TransferenciaAtencion;

// Pruebas unitarias de aceptar y rechazar una transferencia (ODD transferencia-aceptar-escudo).
// Consultor y transacción falsos: no tocan BD. Verifican el orden de las escrituras, que todo vaya
// en una sola transacción, que un segundo intento no escriba nada y que el error se muestre completo.
public class TransferenciaAtencionServiceTests
{
    private const int CodTransferencia = 20900;
    private const int CodReq = 12044;
    private const int CodAtiende = 84;

    // Cantidad real de argumentos de cada procedimiento según information_schema.parameters (2026-12-16).
    private static readonly Dictionary<string, int> ArgumentosReales = new Dictionary<string, int>
    {
        { "GuardaNotaSalida", 35 },
        { "GuardaDetalleSalida", 23 },
        { "GuardaNotaIngreso", 34 },
        { "GuardaDetalleIngreso", 25 },
        { "AprobarTransferencia", 1 },
        { "AgregarUsuarioAtendioTransferencia", 2 },
        { "ActualizaCantidadPendienteAprobadaReqAlmacen", 2 },
        { "ActualizaCantidadPendienteReqAlmacen", 1 },
        { "RechazarTransferencia", 2 },
    };

    private sealed class Llamada
    {
        public string Procedimiento;
        public string Sql;
        public IDictionary<string, object> Parametros;
    }

    // Consultor falso con estado: AprobarTransferencia y RechazarTransferencia cambian lo que lee
    // el siguiente SELECT ... FOR UPDATE, como haría la BD.
    private sealed class ConsultorFalso : IConsultor
    {
        private static readonly Regex Patron = new Regex(@"CALL\s+(\w+)", RegexOptions.Compiled);

        public readonly List<Llamada> Llamadas = new List<Llamada>();
        public readonly Dictionary<string, Exception> Excepciones = new Dictionary<string, Exception>();

        public bool ExisteTransferencia = true;
        public bool Pendiente = true;
        public bool Activa = true;
        public string Atendio = "gisel";
        public int SalidasPrevias;
        public int IngresosPrevios;
        public bool ColumnaUnica = true;
        public int SinStockEnProducto = -1;
        public int VerifSalidas = 1;
        public int VerifIngresos = 1;
        public double VerifCantidadIngreso = 7.0;
        public int Atendido;
        public string VerifMotivo = "Sin stock en origen";

        public Consulta Consultar(string sql, object parametros = null)
        {
            string procedimiento = Registrar(sql, parametros);
            Dictionary<string, object> fila = Responder(sql, procedimiento, parametros as IDictionary<string, object>);
            return new Consulta(limite => fila == null ? new List<Dictionary<string, object>>() : new List<Dictionary<string, object>> { fila });
        }

        public ResultadoEjecucion Ejecutar(string sql, object parametros = null)
        {
            string procedimiento = Registrar(sql, parametros);
            if (procedimiento == "AprobarTransferencia")
            {
                Pendiente = false;
            }

            if (procedimiento == "RechazarTransferencia")
            {
                Activa = false;
            }

            if (procedimiento == "AgregarUsuarioAtendioTransferencia")
            {
                Atendido = Convert.ToInt32(((IDictionary<string, object>)parametros)["codUser"]);
            }

            return new ResultadoEjecucion(0, 1);
        }

        public List<string> Escrituras()
        {
            return Llamadas
                .Where(llamada => llamada.Procedimiento != "SELECT")
                .Select(llamada => llamada.Procedimiento)
                .ToList();
        }

        public List<Llamada> De(string procedimiento)
        {
            return Llamadas.Where(llamada => llamada.Procedimiento == procedimiento).ToList();
        }

        private string Registrar(string sql, object parametros)
        {
            Match coincidencia = Patron.Match(sql);
            string procedimiento = coincidencia.Success
                ? coincidencia.Groups[1].Value
                : sql.TrimStart().Split(' ')[0].ToUpperInvariant();
            Llamadas.Add(new Llamada
            {
                Procedimiento = procedimiento,
                Sql = sql,
                Parametros = parametros as IDictionary<string, object> ?? new Dictionary<string, object>(),
            });

            Exception excepcion;
            if (Excepciones.TryGetValue(procedimiento, out excepcion))
            {
                throw excepcion;
            }

            return procedimiento;
        }

        private Dictionary<string, object> Responder(string sql, string procedimiento, IDictionary<string, object> parametros)
        {
            if (sql.Contains("AS cantidadSalida"))
            {
                return FilaVerificacion();
            }

            if (sql.Contains("AS verifRechazo"))
            {
                return new Dictionary<string, object>
                {
                    { "verifRechazo", 1 },
                    { "activa", Activa ? 1 : 0 },
                    { "atendio", Atendido },
                    { "motivo", VerifMotivo },
                };
            }

            if (sql.Contains("FOR UPDATE"))
            {
                return ExisteTransferencia ? FilaEstado() : null;
            }

            if (sql.Contains("FROM notasalida"))
            {
                return Fila("n", SalidasPrevias);
            }

            if (sql.Contains("FROM notaingreso"))
            {
                return Fila("n", IngresosPrevios);
            }

            if (sql.Contains("information_schema.columns"))
            {
                return Fila("n", ColumnaUnica ? 1 : 0);
            }

            switch (procedimiento)
            {
                case "GuardaNotaSalida":
                    return Fila("newid", 800);
                case "GuardaNotaIngreso":
                    return Fila("newid", 900);
                case "GuardaDetalleSalida":
                    return Fila("newid", Producto(parametros) == SinStockEnProducto ? 0 : 1000);
                case "GuardaDetalleIngreso":
                    return Fila("newid", 1100);
                default:
                    return null;
            }
        }

        // Lo que la BD devolvería para la verificación final, con 2 líneas y 7 unidades en total.
        private Dictionary<string, object> FilaVerificacion()
        {
            return new Dictionary<string, object>
            {
                { "salidas", VerifSalidas },
                { "ingresos", VerifIngresos },
                { "lineasTransferencia", 2 },
                { "lineasSalida", 2 },
                { "lineasIngreso", 2 },
                { "cantidadTransferencia", 7.0 },
                { "cantidadSalida", 7.0 },
                { "cantidadIngreso", VerifCantidadIngreso },
                { "pendiente", Pendiente ? 1 : 0 },
                { "activa", Activa ? 1 : 0 },
                { "atendio", Atendido },
            };
        }

        private Dictionary<string, object> FilaEstado()
        {
            return new Dictionary<string, object>
            {
                { "pendiente", Pendiente ? 1 : 0 },
                { "estado", Activa ? 1 : 0 },
                { "atendio", Pendiente ? (object)DBNull.Value : Atendio },
                { "fechaAtencion", Pendiente ? (object)DBNull.Value : "16/12/2026 10:15" },
            };
        }

        private static int Producto(IDictionary<string, object> parametros)
        {
            object valor;
            return parametros != null && parametros.TryGetValue("codProd", out valor) ? Convert.ToInt32(valor) : -2;
        }

        private static Dictionary<string, object> Fila(string clave, object valor)
        {
            return new Dictionary<string, object> { { clave, valor } };
        }
    }

    // Misma semántica que Db.Transaccion<T>: confirma si la acción termina sin lanzar y revierte si lanza.
    private sealed class TransaccionFalsa
    {
        private readonly ConsultorFalso _consultor;

        public TransaccionFalsa(ConsultorFalso consultor)
        {
            _consultor = consultor;
        }

        public int Confirmadas;
        public int Revertidas;

        public ResultadoOperacion Ejecutar(Func<IConsultor, ResultadoOperacion> accion)
        {
            try
            {
                ResultadoOperacion resultado = accion(_consultor);
                Confirmadas++;
                return resultado;
            }
            catch
            {
                Revertidas++;
                throw;
            }
        }
    }

    private sealed class ProgresoFalso : IProgress<PasoOperacion>
    {
        public readonly List<PasoOperacion> Pasos = new List<PasoOperacion>();

        public void Report(PasoOperacion paso)
        {
            Pasos.Add(paso);
        }

        public PasoOperacion Ultimo(string clave)
        {
            return Pasos.LastOrDefault(paso => paso.Clave == clave);
        }
    }

    private static DatosAceptacionTransferencia Datos(int codReq = CodReq)
    {
        var datos = new DatosAceptacionTransferencia
        {
            CodTransferencia = CodTransferencia,
            CodRequerimientoAlmacen = codReq,
            CodUsuarioAtiende = CodAtiende,
            CodUsuarioTransferencia = 77,
            CodUsuarioSesion = 78,
            CodSucursal = 1,
            AlmacenOrigen = 3,
            AlmacenDestino = 4,
            NombreAlmacenOrigen = "ALMACEN D36-FR",
            NombreAlmacenDestino = "ALMACEN G17-FR",
            CodTransaccion = 15,
            CodTipoDocumento = 14,
            CodSerie = 24,
            Serie = "001",
            NumeroDocumento = "005147",
            Moneda = 1,
            Fecha = new DateTime(2026, 12, 15, 9, 30, 0),
            Comentario = "COMENTARIO DE ALMACEN DESTINO:RQ STOCK",
            MontoBruto = 830.8624,
            Total = 704.1207,
        };
        datos.Lineas.Add(Linea(10682, 5.0, 20.0));
        datos.Lineas.Add(Linea(1724, 2.0, 26.25));
        return datos;
    }

    private static LineaTransferencia Linea(int codProducto, double cantidad, double precio)
    {
        return new LineaTransferencia
        {
            CodProducto = codProducto,
            CodUnidad = 55,
            Descripcion = "PRODUCTO " + codProducto,
            Unidad = "UNIDAD",
            SerieLote = "0",
            Cantidad = cantidad,
            PrecioUnitario = precio,
            Subtotal = cantidad * precio,
            Igv = 1.5,
            ImporteVenta = cantidad * precio,
            PrecioReal = precio,
            ValoReal = precio / 1.18,
        };
    }

    private static ResultadoOperacion Aceptar(
        ConsultorFalso consultor, DatosAceptacionTransferencia datos, ProgresoFalso progreso,
        out TransaccionFalsa transaccion, List<string> registrados = null)
    {
        transaccion = new TransaccionFalsa(consultor);
        Action<string> registrar = registrados == null ? (Action<string>)null : registrados.Add;
        return TransferenciaAtencionService.AceptarEn(transaccion.Ejecutar, datos, progreso, registrar);
    }

    private static ResultadoOperacion Rechazar(
        ConsultorFalso consultor, DatosRechazoTransferencia datos, ProgresoFalso progreso, out TransaccionFalsa transaccion)
    {
        transaccion = new TransaccionFalsa(consultor);
        return TransferenciaAtencionService.RechazarEn(transaccion.Ejecutar, datos, progreso);
    }

    private static DatosRechazoTransferencia DatosRechazo(string motivo = "Sin stock en origen", int codReq = CodReq)
    {
        return new DatosRechazoTransferencia
        {
            CodTransferencia = CodTransferencia,
            CodRequerimientoAlmacen = codReq,
            CodUsuarioAtiende = CodAtiende,
            Motivo = motivo,
        };
    }

    // ------------------------------------------------------------------ aceptar

    [Fact]
    public void Aceptar_ok_escribe_en_el_orden_esperado_y_en_una_sola_transaccion()
    {
        var consultor = new ConsultorFalso();
        var progreso = new ProgresoFalso();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, Datos(), progreso, out tx);

        Assert.True(resultado.Ok, resultado.Mensaje);
        Assert.Equal(1, tx.Confirmadas);
        Assert.Equal(0, tx.Revertidas);
        Assert.Equal(
            new[]
            {
                "GuardaNotaSalida", "GuardaDetalleSalida", "GuardaDetalleSalida", "UPDATE",
                "GuardaNotaIngreso", "GuardaDetalleIngreso", "GuardaDetalleIngreso", "UPDATE",
                "AprobarTransferencia", "AgregarUsuarioAtendioTransferencia",
                "ActualizaCantidadPendienteAprobadaReqAlmacen",
            },
            consultor.Escrituras());
    }

    [Fact]
    public void Aceptar_usa_la_cantidad_real_de_argumentos_de_cada_procedimiento()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx;

        Aceptar(consultor, Datos(), new ProgresoFalso(), out tx);

        foreach (Llamada llamada in consultor.Llamadas.Where(l => ArgumentosReales.ContainsKey(l.Procedimiento)))
        {
            Assert.Equal(ArgumentosReales[llamada.Procedimiento], ContarArgumentos(llamada.Sql, llamada.Procedimiento));
        }
    }

    [Fact]
    public void Aceptar_el_progreso_termina_con_confirmar_solo_despues_de_la_transaccion()
    {
        var consultor = new ConsultorFalso();
        var progreso = new ProgresoFalso();
        TransaccionFalsa tx;

        Aceptar(consultor, Datos(), progreso, out tx);

        foreach (PasoOperacion paso in TransferenciaAtencionTextos.PasosAceptacion(Datos()))
        {
            Assert.Equal(EstadoPaso.Listo, progreso.Ultimo(paso.Clave).Estado);
        }

        Assert.Equal(TransferenciaAtencionTextos.Confirmar, progreso.Pasos[progreso.Pasos.Count - 1].Clave);
    }

    [Fact]
    public void Aceptar_ya_atendida_no_escribe_nada_y_dice_quien_la_atendio()
    {
        var consultor = new ConsultorFalso { Pendiente = false };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, Datos(), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("ya fue atendida por gisel", resultado.Mensaje);
        Assert.Contains("No se guardó nada", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
        Assert.Equal(1, tx.Revertidas);
        Assert.Equal(0, tx.Confirmadas);
    }

    [Fact]
    public void Aceptar_rechazada_antes_no_escribe_nada()
    {
        var consultor = new ConsultorFalso { Activa = false };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, Datos(), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("ya fue rechazada", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
    }

    [Fact]
    public void Aceptar_una_transferencia_inexistente_no_escribe_nada()
    {
        var consultor = new ConsultorFalso { ExisteTransferencia = false };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, Datos(), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("No se encontró la transferencia", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
    }

    [Fact]
    public void Aceptar_dos_veces_seguidas_la_segunda_no_escribe_nada()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx1;
        TransaccionFalsa tx2;

        ResultadoOperacion primera = Aceptar(consultor, Datos(), new ProgresoFalso(), out tx1);
        int escriturasDespuesDeLaPrimera = consultor.Escrituras().Count;
        ResultadoOperacion segunda = Aceptar(consultor, Datos(), new ProgresoFalso(), out tx2);

        Assert.True(primera.Ok, primera.Mensaje);
        Assert.False(segunda.Ok);
        Assert.Equal(escriturasDespuesDeLaPrimera, consultor.Escrituras().Count);
        Assert.Equal(1, tx2.Revertidas);
    }

    [Fact]
    public void Aceptar_con_una_salida_previa_no_crea_otra_nota()
    {
        var consultor = new ConsultorFalso { SalidasPrevias = 1 };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, Datos(), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("nota(s) de salida", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
    }

    [Fact]
    public void Aceptar_con_un_ingreso_previo_no_crea_otra_nota()
    {
        var consultor = new ConsultorFalso { IngresosPrevios = 1 };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, Datos(), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("nota(s) de ingreso", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
    }

    [Fact]
    public void Aceptar_si_falla_el_ingreso_revierte_todo_y_muestra_el_error_exacto()
    {
        var consultor = new ConsultorFalso();
        consultor.Excepciones["GuardaNotaIngreso"] = new InvalidOperationException("Lock wait timeout exceeded");
        var progreso = new ProgresoFalso();
        var registrados = new List<string>();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, Datos(), progreso, out tx, registrados);

        Assert.False(resultado.Ok);
        Assert.Equal(0, tx.Confirmadas);
        Assert.Equal(1, tx.Revertidas);
        Assert.Contains("No se guardó nada", resultado.Mensaje);
        Assert.Contains("Lock wait timeout exceeded", resultado.Mensaje);
        Assert.Contains("Detalle técnico", resultado.Mensaje);
        Assert.DoesNotContain("AprobarTransferencia", consultor.Escrituras());
        Assert.Equal(EstadoPaso.Error, progreso.Ultimo(TransferenciaAtencionTextos.RegistrarIngreso).Estado);
        Assert.Equal(EstadoPaso.Pendiente, progreso.Ultimo(TransferenciaAtencionTextos.RegistrarSalida).Estado);
        Assert.Single(registrados);
        Assert.Contains("Transferencia: " + CodTransferencia, registrados[0]);
    }

    [Fact]
    public void Aceptar_sin_stock_avisa_el_producto_y_revierte()
    {
        var consultor = new ConsultorFalso { SinStockEnProducto = 1724 };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, Datos(), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("No hay stock suficiente del producto código: 1724", resultado.Mensaje);
        Assert.Equal(1, tx.Revertidas);
        Assert.DoesNotContain("GuardaNotaIngreso", consultor.Escrituras());
    }

    [Fact]
    public void Aceptar_llena_la_columna_unica_con_el_codigo_de_la_transferencia()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx;

        Aceptar(consultor, Datos(), new ProgresoFalso(), out tx);

        List<Llamada> actualizaciones = consultor.De("UPDATE");
        Assert.Equal(2, actualizaciones.Count);
        Assert.Contains("notasalida SET codTransferenciaUnica", actualizaciones[0].Sql);
        Assert.Contains("notaingreso SET codTransferenciaUnica", actualizaciones[1].Sql);
        Assert.All(actualizaciones, a => Assert.Equal(CodTransferencia, Convert.ToInt32(a.Parametros["codTrans"])));
    }

    [Fact]
    public void Aceptar_sin_la_columna_unica_igual_acepta_y_no_la_toca()
    {
        var consultor = new ConsultorFalso { ColumnaUnica = false };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, Datos(), new ProgresoFalso(), out tx);

        Assert.True(resultado.Ok, resultado.Mensaje);
        Assert.Empty(consultor.De("UPDATE"));
    }

    [Fact]
    public void Aceptar_sin_requerimiento_no_actualiza_requerimientos()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, Datos(codReq: 0), new ProgresoFalso(), out tx);

        Assert.True(resultado.Ok, resultado.Mensaje);
        Assert.Empty(consultor.De("ActualizaCantidadPendienteAprobadaReqAlmacen"));
    }

    [Fact]
    public void Aceptar_sin_lineas_no_escribe_nada()
    {
        var consultor = new ConsultorFalso();
        DatosAceptacionTransferencia datos = Datos();
        datos.Lineas.Clear();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, datos, new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("no tiene productos", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
    }

    [Fact]
    public void Aceptar_pasa_los_montos_y_las_series_de_la_pantalla()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx;

        Aceptar(consultor, Datos(), new ProgresoFalso(), out tx);

        Llamada salida = consultor.De("GuardaNotaSalida").Single();
        Assert.Equal(3, Convert.ToInt32(salida.Parametros["almOrig"]));
        Assert.Equal("005147", Convert.ToString(salida.Parametros["numDoc"]));
        Assert.Equal(830.8624, Convert.ToDouble(salida.Parametros["bruto"]), 4);
        Assert.Equal(CodTransferencia, Convert.ToInt32(salida.Parametros["codTrans"]));
        Llamada ingreso = consultor.De("GuardaNotaIngreso").Single();
        Assert.Equal(4, Convert.ToInt32(ingreso.Parametros["almDest"]));
        Assert.Equal(CodTransferencia, Convert.ToInt32(ingreso.Parametros["codTrans"]));
    }

    [Fact]
    public void Aceptar_muestra_un_paso_por_producto_en_la_salida_y_en_el_ingreso()
    {
        IReadOnlyList<PasoOperacion> pasos = TransferenciaAtencionTextos.PasosAceptacion(Datos());

        Assert.Equal(
            new[]
            {
                "¿Sigue pendiente la transferencia?",
                "Salida de ALMACEN D36-FR",
                "        ↓  5 UNIDAD  PRODUCTO 10682",
                "        ↓  2 UNIDAD  PRODUCTO 1724",
                "Ingreso a ALMACEN G17-FR",
                "        ↑  5 UNIDAD  PRODUCTO 10682",
                "        ↑  2 UNIDAD  PRODUCTO 1724",
                "Marcar la transferencia como aceptada",
                "Actualizar el requerimiento",
                "Revisar que todo quedó bien",
                "Guardar todo",
            },
            pasos.Select(paso => paso.Texto).ToArray());
        Assert.All(pasos, paso => Assert.Equal(EstadoPaso.Pendiente, paso.Estado));
        Assert.Equal(pasos.Count, pasos.Select(paso => paso.Clave).Distinct().Count());
    }

    [Fact]
    public void Aceptar_ok_cada_producto_pasa_por_en_curso_y_listo()
    {
        var consultor = new ConsultorFalso();
        var progreso = new ProgresoFalso();
        TransaccionFalsa tx;

        Aceptar(consultor, Datos(), progreso, out tx);

        foreach (string clave in new[]
        {
            TransferenciaAtencionTextos.ClaveSalidaProducto(0), TransferenciaAtencionTextos.ClaveSalidaProducto(1),
            TransferenciaAtencionTextos.ClaveIngresoProducto(0), TransferenciaAtencionTextos.ClaveIngresoProducto(1),
        })
        {
            List<EstadoPaso> estados = progreso.Pasos.Where(p => p.Clave == clave).Select(p => p.Estado).ToList();
            Assert.Equal(new[] { EstadoPaso.EnCurso, EstadoPaso.Listo }, estados);
        }
    }

    [Fact]
    public void Aceptar_sin_stock_en_el_segundo_producto_deja_ese_en_error_y_el_primero_revertido()
    {
        var consultor = new ConsultorFalso { SinStockEnProducto = 1724 };
        var progreso = new ProgresoFalso();
        TransaccionFalsa tx;

        Aceptar(consultor, Datos(), progreso, out tx);

        Assert.Equal(EstadoPaso.Error, progreso.Ultimo(TransferenciaAtencionTextos.ClaveSalidaProducto(1)).Estado);
        Assert.Equal(EstadoPaso.Pendiente, progreso.Ultimo(TransferenciaAtencionTextos.ClaveSalidaProducto(0)).Estado);
        Assert.Null(progreso.Ultimo(TransferenciaAtencionTextos.ClaveIngresoProducto(0)));
    }

    [Fact]
    public void Aceptar_ok_cada_paso_listo_informa_sus_segundos()
    {
        var consultor = new ConsultorFalso();
        var progreso = new ProgresoFalso();
        TransaccionFalsa tx;

        Aceptar(consultor, Datos(), progreso, out tx);

        foreach (PasoOperacion paso in TransferenciaAtencionTextos.PasosAceptacion(Datos()))
        {
            PasoOperacion ultimo = progreso.Ultimo(paso.Clave);
            Assert.True(ultimo.Segundos.HasValue, "Sin segundos en: " + paso.Texto);
            Assert.True(ultimo.Segundos.Value >= 0, "Segundos negativos en: " + paso.Texto);
        }

        // Mientras corre no hay tiempo todavía: solo se informa al terminar el paso.
        Assert.False(progreso.Pasos.First(p => p.Estado == EstadoPaso.EnCurso).Segundos.HasValue);
    }

    [Fact]
    public void Aceptar_si_falla_los_pasos_revertidos_conservan_sus_segundos_y_el_que_fallo_tambien()
    {
        var consultor = new ConsultorFalso();
        consultor.Excepciones["GuardaNotaIngreso"] = new InvalidOperationException("Lock wait timeout exceeded");
        var progreso = new ProgresoFalso();
        TransaccionFalsa tx;

        Aceptar(consultor, Datos(), progreso, out tx);

        Assert.True(progreso.Ultimo(TransferenciaAtencionTextos.RegistrarSalida).Segundos.HasValue);
        Assert.True(progreso.Ultimo(TransferenciaAtencionTextos.RegistrarIngreso).Segundos.HasValue);
    }

    [Fact]
    public void Aceptar_si_la_verificacion_final_encuentra_dos_salidas_revierte_todo()
    {
        var consultor = new ConsultorFalso { VerifSalidas = 2 };
        var progreso = new ProgresoFalso();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, Datos(), progreso, out tx);

        Assert.False(resultado.Ok);
        Assert.Equal(0, tx.Confirmadas);
        Assert.Equal(1, tx.Revertidas);
        Assert.Contains("Al revisar, algo no cuadra", resultado.Mensaje);
        Assert.Contains("hay 2 notas de salida (debe haber 1)", resultado.Mensaje);
        Assert.Equal(EstadoPaso.Error, progreso.Ultimo(TransferenciaAtencionTextos.Verificar).Estado);
    }

    [Fact]
    public void Aceptar_si_la_cantidad_del_ingreso_no_coincide_revierte_todo()
    {
        var consultor = new ConsultorFalso { VerifCantidadIngreso = 6.0 };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Aceptar(consultor, Datos(), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Equal(1, tx.Revertidas);
        Assert.Contains("la cantidad del ingreso es 6", resultado.Mensaje);
    }

    [Fact]
    public void Aceptar_verifica_antes_de_confirmar_y_con_la_misma_transaccion()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx;

        Aceptar(consultor, Datos(), new ProgresoFalso(), out tx);

        int verificacion = consultor.Llamadas.FindIndex(l => l.Sql.Contains("AS cantidadSalida"));
        int aprobacion = consultor.Llamadas.FindIndex(l => l.Procedimiento == "AprobarTransferencia");
        Assert.True(verificacion > aprobacion, "La verificación debe correr después de aprobar y antes de confirmar.");
        Assert.Equal(CodTransferencia, Convert.ToInt32(consultor.Llamadas[verificacion].Parametros["codTrans"]));
    }

    // ------------------------------------------------------------------ rechazar

    [Fact]
    public void Rechazar_ok_escribe_en_el_orden_esperado_y_en_una_sola_transaccion()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Rechazar(consultor, DatosRechazo(), new ProgresoFalso(), out tx);

        Assert.True(resultado.Ok, resultado.Mensaje);
        Assert.Equal(1, tx.Confirmadas);
        Assert.Equal(
            new[] { "RechazarTransferencia", "AgregarUsuarioAtendioTransferencia", "ActualizaCantidadPendienteReqAlmacen" },
            consultor.Escrituras());
        Assert.Contains(consultor.Llamadas, l => l.Sql.Contains("AS verifRechazo"));
        foreach (Llamada llamada in consultor.Llamadas.Where(l => ArgumentosReales.ContainsKey(l.Procedimiento)))
        {
            Assert.Equal(ArgumentosReales[llamada.Procedimiento], ContarArgumentos(llamada.Sql, llamada.Procedimiento));
        }
    }

    [Fact]
    public void Rechazar_si_la_revision_no_encuentra_el_motivo_revierte_todo()
    {
        var consultor = new ConsultorFalso { VerifMotivo = "" };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Rechazar(consultor, DatosRechazo(), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Equal(1, tx.Revertidas);
        Assert.Contains("no quedó guardado el motivo", resultado.Mensaje);
    }

    [Fact]
    public void Rechazar_sin_motivo_no_escribe_nada()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Rechazar(consultor, DatosRechazo("   "), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("motivo", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
    }

    [Fact]
    public void Rechazar_una_ya_atendida_no_escribe_nada()
    {
        var consultor = new ConsultorFalso { Pendiente = false };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Rechazar(consultor, DatosRechazo(), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("ya fue atendida", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
    }

    [Fact]
    public void Rechazar_dos_veces_seguidas_la_segunda_no_escribe_nada()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx1;
        TransaccionFalsa tx2;

        ResultadoOperacion primera = Rechazar(consultor, DatosRechazo(), new ProgresoFalso(), out tx1);
        int escrituras = consultor.Escrituras().Count;
        ResultadoOperacion segunda = Rechazar(consultor, DatosRechazo(), new ProgresoFalso(), out tx2);

        Assert.True(primera.Ok, primera.Mensaje);
        Assert.False(segunda.Ok);
        Assert.Contains("ya fue rechazada", segunda.Mensaje);
        Assert.Equal(escrituras, consultor.Escrituras().Count);
    }

    [Fact]
    public void Rechazar_si_falla_actualizar_el_requerimiento_revierte_todo()
    {
        var consultor = new ConsultorFalso();
        consultor.Excepciones["ActualizaCantidadPendienteReqAlmacen"] = new InvalidOperationException("Deadlock found");
        var progreso = new ProgresoFalso();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Rechazar(consultor, DatosRechazo(), progreso, out tx);

        Assert.False(resultado.Ok);
        Assert.Equal(1, tx.Revertidas);
        Assert.Equal(0, tx.Confirmadas);
        Assert.Contains("Deadlock found", resultado.Mensaje);
        Assert.Equal(EstadoPaso.Pendiente, progreso.Ultimo(TransferenciaAtencionTextos.RegistrarRechazo).Estado);
        Assert.Equal(EstadoPaso.Error, progreso.Ultimo(TransferenciaAtencionTextos.ActualizarRequerimiento).Estado);
    }

    // ------------------------------------------------------------------ errores

    [Fact]
    public void DescribirCodigo_clave_duplicada_de_la_columna_unica_dice_que_otra_persona_la_acepto()
    {
        string texto = TransferenciaAtencionService.DescribirCodigo(
            "aceptar la transferencia",
            "Duplicate entry '20900' for key 'uq_notasalida_cod_transferencia_unica'",
            1062,
            "23000");

        Assert.Contains("Otra persona", texto);
        Assert.Contains("No se guardó nada", texto);
        Assert.Contains("MySQL 1062 (SqlState 23000)", texto);
        Assert.Contains("uq_notasalida_cod_transferencia_unica", texto);
    }

    [Fact]
    public void DescribirCodigo_otro_error_muestra_numero_sqlstate_y_mensaje_sin_inventar_causa()
    {
        string texto = TransferenciaAtencionService.DescribirCodigo(
            "aceptar la transferencia", "Lock wait timeout exceeded; try restarting transaction", 1205, "HY000");

        Assert.DoesNotContain("Otra persona", texto);
        Assert.Contains("MySQL 1205 (SqlState HY000): Lock wait timeout exceeded", texto);
        Assert.Contains("No se pudo aceptar la transferencia. No se guardó nada.", texto);
    }

    [Fact]
    public void DescribirCodigo_clave_duplicada_de_otra_clave_no_se_confunde_con_la_transferencia()
    {
        string texto = TransferenciaAtencionService.DescribirCodigo(
            "aceptar la transferencia", "Duplicate entry '001-005147' for key 'serie_numdoc'", 1062, "23000");

        Assert.DoesNotContain("Otra persona", texto);
        Assert.Contains("serie_numdoc", texto);
    }

    private static int ContarArgumentos(string sql, string procedimiento)
    {
        int inicio = sql.IndexOf("CALL " + procedimiento + "(", StringComparison.Ordinal) + ("CALL " + procedimiento + "(").Length;
        int profundidad = 1;
        int argumentos = 1;
        bool enTexto = false;
        for (int i = inicio; i < sql.Length && profundidad > 0; i++)
        {
            char c = sql[i];
            if (c == '\'')
            {
                enTexto = !enTexto;
            }
            else if (!enTexto && c == '(')
            {
                profundidad++;
            }
            else if (!enTexto && c == ')')
            {
                profundidad--;
            }
            else if (!enTexto && profundidad == 1 && c == ',')
            {
                argumentos++;
            }
        }

        return argumentos;
    }
}
