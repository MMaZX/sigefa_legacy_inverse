using System;
using System.Collections.Generic;
using System.Linq;
using SIGEFA.Administradores.AnulacionVenta;
using SIGEFA.Administradores.ReqVenta;
using SIGEFA.Administradores.TransferenciaAtencion;
using SIGEFA.Conexion;
using Xunit;

namespace SIGEFA.Tests.AnulacionVenta;

// Pruebas unitarias con consultor falso: no tocan BD. Cubren los rechazos (no se escribe nada) y los pasos.
public class AnulacionVentaServiceTests
{
    private sealed class ConsultorFalso : IConsultor
    {
        public int Anulada;
        public string Nota = "N";
        public string Sunat = "100";
        public int Entregas;
        public readonly List<string> Escrituras = new List<string>();

        public Consulta Consultar(string sql, object parametros = null)
        {
            if (sql.Contains("CALL "))
            {
                Escrituras.Add(sql);
            }

            Dictionary<string, object> fila = null;
            if (sql.Contains("FROM factura_venta WHERE"))
            {
                fila = new Dictionary<string, object> { { "anulado", Anulada }, { "nota", Nota } };
            }
            else if (sql.Contains("FROM repositorio"))
            {
                fila = new Dictionary<string, object> { { "estadosunat", Sunat } };
            }
            else if (sql.Contains("FROM entrega"))
            {
                fila = new Dictionary<string, object> { { "activas", Entregas } };
            }

            return new Consulta(limite => fila == null
                ? new List<Dictionary<string, object>>()
                : new List<Dictionary<string, object>> { fila });
        }

        public ResultadoEjecucion Ejecutar(string sql, object parametros = null)
        {
            Escrituras.Add(sql);
            return new ResultadoEjecucion(0, 1);
        }
    }

    private static AnulacionVentaDatos Datos()
    {
        return new AnulacionVentaDatos { CodFacturaVenta = 1, CodAlmacen = 1, CodUsuarioAutoriza = 1 };
    }

    private static ResultadoOperacion Anular(ConsultorFalso consultor)
    {
        return AnulacionVentaService.AnularEn(accion => accion(consultor), Datos(), null);
    }

    [Theory]
    [InlineData(1, "N", "100", 0, "La venta ya está anulada.")]
    [InlineData(0, "S", "100", 0, "La venta ya tiene una nota de crédito.")]
    [InlineData(0, "N", "0", 0, "La venta ya fue enviada a SUNAT. Use nota de crédito.")]
    [InlineData(0, "N", "100", 1, "La venta tiene entregas activas.")]
    public void Rechazo_NoEscribeNada(int anulada, string nota, string sunat, int entregas, string motivo)
    {
        var consultor = new ConsultorFalso { Anulada = anulada, Nota = nota, Sunat = sunat, Entregas = entregas };

        ResultadoOperacion resultado = Anular(consultor);

        Assert.False(resultado.Ok);
        Assert.Equal(motivo + " No se guardó ningún cambio.", resultado.Mensaje);
        Assert.Empty(consultor.Escrituras);
    }

    [Fact]
    public void SinNotaDeSalida_Falla_ParaRevertirLaTransaccion()
    {
        var consultor = new ConsultorFalso();

        ResultadoOperacion resultado = Anular(consultor);

        Assert.False(resultado.Ok);
        Assert.StartsWith("La venta no tiene nota de salida.", resultado.Mensaje);
        Assert.Contains("AnularFacturaVenta", Assert.Single(consultor.Escrituras));
    }

    [Fact]
    public void Pasos_SinPagosNiDespacho_NoLosMuestra()
    {
        List<string> claves = AnulacionVentaTextos.Pasos(Datos()).Select(paso => paso.Clave).ToList();

        Assert.Equal(
            new[]
            {
                AnulacionVentaTextos.Comprobar, AnulacionVentaTextos.Anular, AnulacionVentaTextos.Devolver,
                AnulacionVentaTextos.Verificar, AnulacionVentaTextos.Confirmar,
            },
            claves);
    }

    [Fact]
    public void Pasos_ConRequerimiento_NoRepiteClaves()
    {
        AnulacionVentaDatos datos = Datos();
        datos.TienePagos = true;
        datos.TieneDespacho = true;
        datos.CodRequerimiento = 5;
        datos.Productos.Add(new LineaTransferencia { CodProducto = 7, Cantidad = 3, Descripcion = "CEMENTO" });

        List<string> claves = AnulacionVentaTextos.Pasos(datos).Select(paso => paso.Clave).ToList();

        Assert.Equal(claves.Count, claves.Distinct().Count());
        Assert.Contains(ReqVentaTextos.CrearExtorno, claves);
        Assert.Equal(AnulacionVentaTextos.Confirmar, claves.Last());
    }
}
