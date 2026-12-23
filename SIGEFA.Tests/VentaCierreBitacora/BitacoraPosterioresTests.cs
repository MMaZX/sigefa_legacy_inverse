using System;
using System.Collections.Generic;
using System.Linq;
using SIGEFA.Administradores.VentaCierreBitacora;
using SIGEFA.Conexion;
using Xunit;

namespace SIGEFA.Tests.VentaCierreBitacora;

// Guardado de los pasos posteriores al guardado de la venta. Consultor falso: no toca BD.
public class BitacoraPosterioresTests
{
    private const long LogId = 2846;

    private sealed class Llamada
    {
        public string Sql;
        public IDictionary<string, object> Parametros;
    }

    private sealed class ConsultorFalso : IConsultor
    {
        public readonly List<Llamada> Llamadas = new List<Llamada>();
        public bool TieneCompleto = true;
        public bool TieneAdvertencia = true;
        public bool TieneContador = true;
        public int SiguienteOrden = 14;
        public Exception FallaAlInsertar;

        public Consulta Consultar(string sql, object parametros = null)
        {
            Registrar(sql, parametros);
            Dictionary<string, object> fila;
            if (sql.Contains("information_schema"))
            {
                fila = new Dictionary<string, object>
                {
                    { "tieneCompleto", TieneCompleto ? 1 : 0 },
                    { "tieneAdvertencia", TieneAdvertencia ? 1 : 0 },
                    { "tieneContador", TieneContador ? 1 : 0 },
                };
            }
            else
            {
                fila = new Dictionary<string, object> { { "siguiente", SiguienteOrden } };
            }

            return new Consulta(limite => new List<Dictionary<string, object>> { fila });
        }

        public ResultadoEjecucion Ejecutar(string sql, object parametros = null)
        {
            Registrar(sql, parametros);
            if (FallaAlInsertar != null && sql.StartsWith("INSERT", StringComparison.Ordinal))
            {
                throw FallaAlInsertar;
            }

            return new ResultadoEjecucion(0, 1);
        }

        public List<Llamada> Inserciones()
        {
            return Llamadas.Where(l => l.Sql.StartsWith("INSERT", StringComparison.Ordinal)).ToList();
        }

        private void Registrar(string sql, object parametros)
        {
            Llamadas.Add(new Llamada { Sql = sql, Parametros = parametros as IDictionary<string, object> ?? new Dictionary<string, object>() });
        }
    }

    private static readonly DateTime Hora = new DateTime(2026, 12, 16, 18, 54, 45);

    private static PasoPosteriorBitacora Advertencia(string paso, string completo)
    {
        return new PasoPosteriorBitacora(paso, EstadoPosterior.Advertencia, Hora, 1230, 500062, "Frase corta y clara.", completo);
    }

    [Fact]
    public void Guarda_el_mensaje_completo_la_frase_corta_y_los_milisegundos()
    {
        var consultor = new ConsultorFalso();
        string completo = new string('M', 2500);

        int advertencias = new BitacoraPosteriores(consultor).Registrar(
            LogId, new[] { Advertencia("crearDespacho", completo) });

        Assert.Equal(1, advertencias);
        Llamada insercion = consultor.Inserciones().Single();
        Assert.Contains("detalle_completo", insercion.Sql);
        Assert.Equal("ADVERTENCIA", insercion.Parametros["resultado"]);
        Assert.Equal("Frase corta y clara.", insercion.Parametros["detalle"]);
        Assert.Equal(completo, insercion.Parametros["completo"]);
        Assert.Equal(1230, insercion.Parametros["duracionMs"]);
        Assert.Equal(14, insercion.Parametros["orden"]);
        Assert.Equal(LogId, insercion.Parametros["logId"]);
    }

    [Fact]
    public void Los_pasos_siguen_el_orden_del_ultimo_evento_y_cuenta_solo_advertencias()
    {
        var consultor = new ConsultorFalso { SiguienteOrden = 20 };
        var pasos = new[]
        {
            Advertencia("crearDespacho", "uno"),
            new PasoPosteriorBitacora("guardarCodigoBarras", EstadoPosterior.Omitido, Hora, 3, null, "sin pedidos", null),
            Advertencia("generarComprobanteElectronico", "dos"),
            new PasoPosteriorBitacora("imprimirComprobante", EstadoPosterior.Ok, Hora, 800, null, null, null),
        };

        int advertencias = new BitacoraPosteriores(consultor).Registrar(LogId, pasos);

        Assert.Equal(2, advertencias);
        List<Llamada> inserciones = consultor.Inserciones();
        Assert.Equal(new object[] { 20, 21, 22, 23 }, inserciones.Select(i => i.Parametros["orden"]).ToArray());
        Assert.Equal(new object[] { "ADVERTENCIA", "INFO", "ADVERTENCIA", "OK" }, inserciones.Select(i => i.Parametros["resultado"]).ToArray());
        Assert.Equal("Omitido: sin pedidos", inserciones[1].Parametros["detalle"]);
        Llamada contador = consultor.Llamadas.Single(l => l.Sql.StartsWith("UPDATE venta_cierre_log SET advertencias", StringComparison.Ordinal));
        Assert.Equal(2, contador.Parametros["n"]);
    }

    [Fact]
    public void Sin_las_columnas_nuevas_guarda_lo_que_cabe_en_las_viejas_y_no_pierde_el_aviso()
    {
        var consultor = new ConsultorFalso { TieneCompleto = false, TieneAdvertencia = false, TieneContador = false };

        int advertencias = new BitacoraPosteriores(consultor).Registrar(
            LogId, new[] { Advertencia("crearDespacho", "texto completo largo") });

        Assert.Equal(1, advertencias);
        Llamada insercion = consultor.Inserciones().Single();
        Assert.DoesNotContain("detalle_completo", insercion.Sql);
        Assert.Equal("INFO", insercion.Parametros["resultado"]);
        Assert.Equal("ADVERTENCIA: Frase corta y clara.", insercion.Parametros["detalle"]);
        Assert.DoesNotContain(consultor.Llamadas, l => l.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
    }

    [Fact]
    public void La_frase_corta_se_recorta_a_300_caracteres_pero_el_completo_no()
    {
        var consultor = new ConsultorFalso();
        var paso = new PasoPosteriorBitacora(
            "crearDespacho", EstadoPosterior.Advertencia, Hora, 10, null, new string('r', 500), new string('c', 5000));

        new BitacoraPosteriores(consultor).Registrar(LogId, new[] { paso });

        Llamada insercion = consultor.Inserciones().Single();
        Assert.Equal(300, ((string)insercion.Parametros["detalle"]).Length);
        Assert.Equal(5000, ((string)insercion.Parametros["completo"]).Length);
    }

    [Fact]
    public void Sin_pasos_o_sin_log_no_toca_la_base()
    {
        var consultor = new ConsultorFalso();
        var posteriores = new BitacoraPosteriores(consultor);

        Assert.Equal(0, posteriores.Registrar(LogId, new PasoPosteriorBitacora[0]));
        Assert.Equal(0, posteriores.Registrar(0, new[] { Advertencia("crearDespacho", "x") }));
        Assert.Empty(consultor.Llamadas);
    }

    [Fact]
    public void Si_la_base_falla_la_excepcion_sube_para_que_quien_llama_la_atrape()
    {
        var consultor = new ConsultorFalso { FallaAlInsertar = new InvalidOperationException("sin conexión") };

        Assert.Throws<InvalidOperationException>(() =>
            new BitacoraPosteriores(consultor).Registrar(LogId, new[] { Advertencia("crearDespacho", "x") }));
    }
}
