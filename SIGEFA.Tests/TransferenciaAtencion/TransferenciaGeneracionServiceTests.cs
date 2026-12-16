using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SIGEFA.Administradores.ReqVenta;
using SIGEFA.Administradores.TransferenciaAtencion;
using SIGEFA.Conexion;
using Xunit;

namespace SIGEFA.Tests.TransferenciaAtencion;

// Pruebas unitarias de "Generar TD" desde un requerimiento (ODD transferencia-generar-td-escudo).
// Consultor y transacción falsos: no tocan BD. Verifican el orden de las escrituras, que todo vaya en una
// sola transacción, que un segundo intento vea el pendiente ya descontado y que el error se muestre completo.
public class TransferenciaGeneracionServiceTests
{
    private const int CodReq = 12175;
    private const int CodUsuario = 84;

    // Cantidad real de argumentos de cada procedimiento según information_schema.parameters (2026-12-16).
    private static readonly Dictionary<string, int> ArgumentosReales = new Dictionary<string, int>
    {
        { "GuardaTransferencia", 24 },
        { "RegistrarTransferenciaRequerimientoAlmacen", 3 },
        { "GuardaDetalleTransferencia", 24 },
        { "ActualizaCantidadPendienteReqAlmacen", 1 },
        { "ActualizaEstadoReqAlmacen", 2 },
        { "MuestraUltimoPrecioCompraPorProductoyUnidad", 3 },
    };

    private sealed class Llamada
    {
        public string Procedimiento;
        public string Sql;
        public IDictionary<string, object> Parametros;
    }

    // Consultor falso con estado: las líneas guardadas descuentan el pendiente cuando se recalcula, como la BD.
    private sealed class ConsultorFalso : IConsultor
    {
        private static readonly Regex Patron = new Regex(@"CALL\s+(\w+)", RegexOptions.Compiled);

        public readonly List<Llamada> Llamadas = new List<Llamada>();
        public readonly Dictionary<string, double> Pendientes = new Dictionary<string, double>();
        private readonly List<KeyValuePair<int, double>> _guardadas = new List<KeyValuePair<int, double>>();

        public int EstadoRequerimiento = 11;
        public bool ExisteRequerimiento = true;
        public bool SinSerie;
        public int FallaDetalleEnProducto = -1;
        public int VerifLineas = 2;
        public double VerifCantidad = 7.0;
        public int VerifNegativos;

        public ConsultorFalso()
        {
            Pendientes["101"] = 5.0;
            Pendientes["102"] = 2.0;
        }

        public Consulta Consultar(string sql, object parametros = null)
        {
            string procedimiento = Registrar(sql, parametros);
            List<Dictionary<string, object>> filas = Responder(sql, procedimiento, parametros as IDictionary<string, object>);
            return new Consulta(limite => filas);
        }

        public ResultadoEjecucion Ejecutar(string sql, object parametros = null)
        {
            string procedimiento = Registrar(sql, parametros);
            if (procedimiento == "ActualizaCantidadPendienteReqAlmacen")
            {
                foreach (KeyValuePair<int, double> guardada in _guardadas)
                {
                    Pendientes[guardada.Key.ToString()] = Math.Max(-100, Pendientes[guardada.Key.ToString()] - guardada.Value);
                }

                _guardadas.Clear();
            }

            return new ResultadoEjecucion(0, 1);
        }

        public List<string> Escrituras()
        {
            return Llamadas
                .Where(llamada => llamada.Procedimiento != "SELECT" && llamada.Procedimiento != "MuestraUltimoPrecioCompraPorProductoyUnidad")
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
            return procedimiento;
        }

        private List<Dictionary<string, object>> Responder(string sql, string procedimiento, IDictionary<string, object> parametros)
        {
            if (sql.Contains("FROM req_almacen"))
            {
                return ExisteRequerimiento ? Una("estado", EstadoRequerimiento) : new List<Dictionary<string, object>>();
            }

            if (sql.Contains("FROM detalle_req_almacen WHERE id_req_almacen = @codReq FOR UPDATE"))
            {
                return Pendientes.Select(par => new Dictionary<string, object>
                {
                    { "codDetalle", int.Parse(par.Key) },
                    { "pendiente", par.Value },
                }).ToList();
            }

            if (sql.Contains("FROM serie"))
            {
                return SinSerie
                    ? new List<Dictionary<string, object>>()
                    : new List<Dictionary<string, object>>
                    {
                        new Dictionary<string, object> { { "codSerie", 24 }, { "serie", "001" }, { "numeracion", 12821 } },
                    };
            }

            if (sql.Contains("AS verifGeneracion"))
            {
                return new List<Dictionary<string, object>>
                {
                    new Dictionary<string, object>
                    {
                        { "verifGeneracion", 1 },
                        { "valida", 1 },
                        { "lineas", VerifLineas },
                        { "cantidad", VerifCantidad },
                        { "negativos", VerifNegativos },
                    },
                };
            }

            switch (procedimiento)
            {
                case "MuestraUltimoPrecioCompraPorProductoyUnidad":
                    return Una("ultimo_precio_compra", 10.0m);
                case "GuardaTransferencia":
                    return Una("newid", 700);
                case "GuardaDetalleTransferencia":
                    return GuardarDetalle(parametros);
                default:
                    return new List<Dictionary<string, object>>();
            }
        }

        private List<Dictionary<string, object>> GuardarDetalle(IDictionary<string, object> parametros)
        {
            if (Convert.ToInt32(parametros["codProd"]) == FallaDetalleEnProducto)
            {
                return Una("newid", 0);
            }

            _guardadas.Add(new KeyValuePair<int, double>(Convert.ToInt32(parametros["codDet"]), Convert.ToDouble(parametros["cant"])));
            return Una("newid", 1000);
        }

        private static List<Dictionary<string, object>> Una(string clave, object valor)
        {
            return new List<Dictionary<string, object>> { new Dictionary<string, object> { { clave, valor } } };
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

    private static DatosGeneracionTransferencia Datos(double cantidad1 = 5.0, double cantidad2 = 2.0)
    {
        var datos = new DatosGeneracionTransferencia
        {
            CodRequerimiento = CodReq,
            CodUsuario = CodUsuario,
            AlmacenOrigen = 3,
            AlmacenDestino = 4,
            Comentario = "Comentario de Almacen Destino:\nRQ STOCK",
            IgvPorcentaje = 18.0,
        };
        datos.Lineas.Add(new LineaGeneracion { CodDetalle = 101, CodProducto = 10682, CodUnidad = 55, Cantidad = cantidad1, Descripcion = "DISCO ULTRAFINO", Unidad = "UNIDAD" });
        datos.Lineas.Add(new LineaGeneracion { CodDetalle = 102, CodProducto = 1724, CodUnidad = 55, Cantidad = cantidad2, Descripcion = "PEGAMENTO OATEY", Unidad = "UNIDAD" });
        return datos;
    }

    private static ResultadoOperacion Generar(
        ConsultorFalso consultor, DatosGeneracionTransferencia datos, ProgresoFalso progreso,
        out TransaccionFalsa transaccion, List<string> registrados = null)
    {
        transaccion = new TransaccionFalsa(consultor);
        Action<string> registrar = registrados == null ? (Action<string>)null : registrados.Add;
        return TransferenciaGeneracionService.GenerarEn(transaccion.Ejecutar, datos, progreso, registrar);
    }

    [Fact]
    public void Generar_ok_escribe_en_el_orden_esperado_y_en_una_sola_transaccion()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Generar(consultor, Datos(), new ProgresoFalso(), out tx);

        Assert.True(resultado.Ok, resultado.Mensaje);
        Assert.Contains("001-012821", resultado.Mensaje);
        Assert.Equal(1, tx.Confirmadas);
        Assert.Equal(0, tx.Revertidas);
        Assert.Equal(
            new[]
            {
                "GuardaTransferencia", "RegistrarTransferenciaRequerimientoAlmacen",
                "GuardaDetalleTransferencia", "GuardaDetalleTransferencia",
                "ActualizaCantidadPendienteReqAlmacen", "ActualizaEstadoReqAlmacen",
            },
            consultor.Escrituras());
    }

    [Fact]
    public void Generar_usa_la_cantidad_real_de_argumentos_de_cada_procedimiento()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx;

        Generar(consultor, Datos(), new ProgresoFalso(), out tx);

        foreach (Llamada llamada in consultor.Llamadas.Where(l => ArgumentosReales.ContainsKey(l.Procedimiento)))
        {
            Assert.Equal(ArgumentosReales[llamada.Procedimiento], ContarArgumentos(llamada.Sql, llamada.Procedimiento));
        }
    }

    [Fact]
    public void Generar_calcula_los_montos_como_el_legacy_y_recorta_el_comentario()
    {
        var consultor = new ConsultorFalso();
        DatosGeneracionTransferencia datos = Datos();
        datos.Comentario = new string('x', 200);
        TransaccionFalsa tx;

        Generar(consultor, datos, new ProgresoFalso(), out tx);

        Llamada cabecera = consultor.De("GuardaTransferencia").Single();
        Assert.Equal(70.0, Convert.ToDouble(cabecera.Parametros["bruto"]), 4);
        Assert.Equal(70.0, Convert.ToDouble(cabecera.Parametros["total"]), 4);
        Assert.Equal(70.0 - 70.0 / 1.18, Convert.ToDouble(cabecera.Parametros["igv"]), 4);
        Assert.Equal(110, Convert.ToString(cabecera.Parametros["comentario"]).Length);
        Assert.Equal("012821", Convert.ToString(cabecera.Parametros["numDoc"]));
        Llamada detalle = consultor.De("GuardaDetalleTransferencia").First();
        Assert.Equal(101, Convert.ToInt32(detalle.Parametros["codDet"]));
        Assert.Equal(5.0, Convert.ToDouble(detalle.Parametros["cant"]), 4);
    }

    [Fact]
    public void Generar_dos_veces_seguidas_la_segunda_ve_el_pendiente_descontado_y_no_escribe()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx1;
        TransaccionFalsa tx2;

        ResultadoOperacion primera = Generar(consultor, Datos(), new ProgresoFalso(), out tx1);
        int escrituras = consultor.Escrituras().Count;
        ResultadoOperacion segunda = Generar(consultor, Datos(), new ProgresoFalso(), out tx2);

        Assert.True(primera.Ok, primera.Mensaje);
        Assert.False(segunda.Ok);
        Assert.Contains("solo quedan 0 por enviar", segunda.Mensaje);
        Assert.Contains("otra persona", segunda.Mensaje);
        Assert.Equal(escrituras, consultor.Escrituras().Count);
        Assert.Equal(1, tx2.Revertidas);
    }

    [Fact]
    public void Generar_mas_de_lo_pendiente_no_escribe_nada()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Generar(consultor, Datos(cantidad1: 6.0), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("DISCO ULTRAFINO solo quedan 5 por enviar y se quieren enviar 6", resultado.Mensaje);
        Assert.Contains("No se guardó nada", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
        Assert.Equal(1, tx.Revertidas);
    }

    [Fact]
    public void Generar_una_cantidad_en_cero_no_escribe_nada()
    {
        var consultor = new ConsultorFalso();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Generar(consultor, Datos(cantidad2: 0.0), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("mayor que cero", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
    }

    [Theory]
    [InlineData(7)]
    [InlineData(12)]
    public void Generar_con_un_requerimiento_pendiente_o_anulado_no_escribe_nada(int estado)
    {
        var consultor = new ConsultorFalso { EstadoRequerimiento = estado };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Generar(consultor, Datos(), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("ya no permite generar transferencias", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
    }

    [Fact]
    public void Generar_con_un_requerimiento_inexistente_no_escribe_nada()
    {
        var consultor = new ConsultorFalso { ExisteRequerimiento = false };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Generar(consultor, Datos(), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("No se encontró el requerimiento", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
    }

    [Fact]
    public void Generar_sin_serie_no_escribe_nada()
    {
        var consultor = new ConsultorFalso { SinSerie = true };
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Generar(consultor, Datos(), new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("No hay una serie de transferencias", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
    }

    [Fact]
    public void Generar_sin_lineas_no_escribe_nada()
    {
        var consultor = new ConsultorFalso();
        DatosGeneracionTransferencia datos = Datos();
        datos.Lineas.Clear();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Generar(consultor, datos, new ProgresoFalso(), out tx);

        Assert.False(resultado.Ok);
        Assert.Contains("No hay cantidades para enviar", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras());
    }

    [Fact]
    public void Generar_si_falla_el_segundo_producto_revierte_todo_y_marca_ese_producto()
    {
        var consultor = new ConsultorFalso { FallaDetalleEnProducto = 1724 };
        var progreso = new ProgresoFalso();
        var registrados = new List<string>();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Generar(consultor, Datos(), progreso, out tx, registrados);

        Assert.False(resultado.Ok);
        Assert.Equal(0, tx.Confirmadas);
        Assert.Equal(1, tx.Revertidas);
        Assert.Contains("No se pudo guardar el producto 1724", resultado.Mensaje);
        Assert.DoesNotContain("ActualizaEstadoReqAlmacen", consultor.Escrituras());
        Assert.Equal(EstadoPaso.Error, progreso.Ultimo(TransferenciaAtencionTextos.ClaveProductoTransferencia(1)).Estado);
        Assert.Equal(EstadoPaso.Pendiente, progreso.Ultimo(TransferenciaAtencionTextos.ClaveProductoTransferencia(0)).Estado);
        Assert.Equal(EstadoPaso.Pendiente, progreso.Ultimo(TransferenciaAtencionTextos.CrearTransferencia).Estado);
        Assert.Single(registrados);
        Assert.Contains("Requerimiento: " + CodReq, registrados[0]);
    }

    [Fact]
    public void Generar_si_la_revision_final_no_cuadra_revierte_todo()
    {
        var consultor = new ConsultorFalso { VerifLineas = 1, VerifNegativos = 1 };
        var progreso = new ProgresoFalso();
        TransaccionFalsa tx;

        ResultadoOperacion resultado = Generar(consultor, Datos(), progreso, out tx);

        Assert.False(resultado.Ok);
        Assert.Equal(1, tx.Revertidas);
        Assert.Contains("Al revisar, algo no cuadra", resultado.Mensaje);
        Assert.Contains("la transferencia tiene 1 productos (deben ser 2)", resultado.Mensaje);
        Assert.Contains("pendientes negativas", resultado.Mensaje);
        Assert.Equal(EstadoPaso.Error, progreso.Ultimo(TransferenciaAtencionTextos.Verificar).Estado);
    }

    [Fact]
    public void Generar_muestra_un_paso_por_producto_con_frases_simples()
    {
        IReadOnlyList<PasoOperacion> pasos = TransferenciaAtencionTextos.PasosGeneracion(Datos());

        Assert.Equal(
            new[]
            {
                "¿El requerimiento sigue disponible?",
                "Tomar el número de la transferencia",
                "Crear la transferencia",
                "        →  5 UNIDAD  DISCO ULTRAFINO",
                "        →  2 UNIDAD  PEGAMENTO OATEY",
                "Actualizar el requerimiento",
                "Revisar que todo quedó bien",
                "Guardar todo",
            },
            pasos.Select(paso => paso.Texto).ToArray());
        Assert.Equal(pasos.Count, pasos.Select(paso => paso.Clave).Distinct().Count());
    }

    [Fact]
    public void Generar_ok_cada_paso_pasa_por_en_curso_y_listo_con_sus_segundos()
    {
        var consultor = new ConsultorFalso();
        var progreso = new ProgresoFalso();
        TransaccionFalsa tx;

        Generar(consultor, Datos(), progreso, out tx);

        foreach (PasoOperacion paso in TransferenciaAtencionTextos.PasosGeneracion(Datos()))
        {
            List<PasoOperacion> avances = progreso.Pasos.Where(p => p.Clave == paso.Clave).ToList();
            Assert.Equal(new[] { EstadoPaso.EnCurso, EstadoPaso.Listo }, avances.Select(p => p.Estado).ToArray());
            Assert.True(avances.Last().Segundos.HasValue, "Sin segundos en: " + paso.Texto);
        }

        Assert.Equal(TransferenciaAtencionTextos.Confirmar, progreso.Pasos[progreso.Pasos.Count - 1].Clave);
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
