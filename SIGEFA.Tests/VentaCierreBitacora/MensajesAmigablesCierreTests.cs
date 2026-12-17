using SIGEFA.Administradores.VentaCierreBitacora;
using Xunit;

namespace SIGEFA.Tests.VentaCierreBitacora;

// Frases entendibles para los avisos posteriores al guardado. Los mensajes de entrada son los reales de la
// venta 530981 (2026-12-16): impresora inválida, certificado ausente y columna desconocida del reporte.
public class MensajesAmigablesCierreTests
{
    [Fact]
    public void Impresora_invalida_en_el_despacho_dice_que_el_despacho_si_se_creo()
    {
        string frase = MensajesAmigablesCierre.Resumir(
            "Crear despacho",
            "System.Runtime.InteropServices.COMException",
            "No se pudo imprimir el despacho 9596: Impresora especificada no válida.\ntemp_e005bbce.rpt");

        Assert.Equal(
            "El despacho 9596 se creó, pero no se pudo imprimir: la impresora configurada no existe en esta PC.",
            frase);
    }

    [Fact]
    public void Impresora_invalida_en_el_comprobante_no_menciona_el_despacho()
    {
        string frase = MensajesAmigablesCierre.Resumir(
            "Imprimir comprobante", null, "No se pudo imprimir el comprobante 001-393: Impresora especificada no válida.");

        Assert.Equal(
            "No se pudo imprimir el comprobante 001-393: la impresora configurada no existe en esta PC.",
            frase);
    }

    [Fact]
    public void Certificado_ausente_dice_que_falta_en_esta_pc_sin_la_ruta_tecnica()
    {
        string frase = MensajesAmigablesCierre.Resumir(
            "Generar comprobante electrónico",
            null,
            "No se pudo generar el comprobante electrónico: no se encontró el certificado digital en C:\\DOCUMENTOS\\CERTIFIK\\certificado.pfx");

        Assert.Equal("No se generó el comprobante electrónico: falta el certificado digital en esta PC.", frase);
        Assert.DoesNotContain("C:\\", frase);
    }

    [Fact]
    public void Columna_desconocida_del_reporte_pide_actualizar_la_base()
    {
        string frase = MensajesAmigablesCierre.Resumir(
            "Imprimir comprobante",
            "MySql.Data.MySqlClient.MySqlException",
            "No se pudo imprimir el comprobante 001-39323: Unknown column 'PV.DocumentoReferenciaAnticipo' in 'field list'");

        Assert.Contains("la base de datos no tiene el dato \"PV.DocumentoReferenciaAnticipo\"", frase);
        Assert.Contains("Hay que actualizar la base.", frase);
        Assert.DoesNotContain("field list", frase);
    }

    [Theory]
    [InlineData("Unable to connect to any of the specified MySQL hosts.", "No hay conexión con la base de datos o con el servidor.")]
    [InlineData("Timeout expired. The timeout period elapsed", "La operación tardó demasiado y se canceló.")]
    public void Errores_de_conexion_y_tiempo_se_explican_sin_jerga(string mensaje, string esperado)
    {
        Assert.Equal(esperado, MensajesAmigablesCierre.Resumir("Crear despacho", null, mensaje));
    }

    [Theory]
    [InlineData("Crear despacho", "el despacho")]
    [InlineData("Guardar código de barras", "el código de barras")]
    [InlineData("Generar comprobante electrónico", "el comprobante electrónico")]
    [InlineData("Imprimir comprobante", "la impresión del comprobante")]
    public void Un_mensaje_desconocido_nombra_el_paso_y_conserva_la_primera_linea(string paso, string que)
    {
        string frase = MensajesAmigablesCierre.Resumir(paso, null, "Algo raro pasó\nsegunda línea");

        Assert.Equal("No se pudo completar " + que + ": Algo raro pasó", frase);
    }

    [Fact]
    public void Sin_mensaje_igual_devuelve_una_frase()
    {
        Assert.Equal("No se pudo completar: el despacho.", MensajesAmigablesCierre.Resumir("Crear despacho", null, null));
    }

    [Fact]
    public void Una_frase_larga_se_recorta_a_160_caracteres()
    {
        string frase = MensajesAmigablesCierre.Resumir("Crear despacho", null, new string('x', 500));

        Assert.Equal(160, frase.Length);
        Assert.EndsWith("...", frase);
    }
}
