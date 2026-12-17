using System;
using System.Text.RegularExpressions;

namespace SIGEFA.Administradores.VentaCierreBitacora;

// Frases cortas y entendibles para los avisos de los pasos posteriores al guardado de la venta.
// Función pura: recibe el paso, el tipo de excepción y el mensaje tal cual llegaron y devuelve una sola frase
// sin jerga. El mensaje técnico original no se toca: se sigue mostrando y guardando aparte.
public static class MensajesAmigablesCierre
{
    private const int LargoMaximo = 160;

    private static readonly Regex Impresion = new Regex(
        @"imprimir\s+el\s+(despacho|comprobante)\s+([\w\-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ColumnaDesconocida = new Regex(
        @"Unknown column '([^']+)'", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Una frase para la fila del paso y para la bitácora.
    public static string Resumir(string paso, string tipoExcepcion, string mensaje)
    {
        string texto = mensaje ?? string.Empty;
        string frase = Conocida(paso, texto) ?? PorPaso(paso, texto);
        return Recortar(frase, LargoMaximo);
    }

    private static string Conocida(string paso, string mensaje)
    {
        if (Contiene(mensaje, "impresora") && Contiene(mensaje, "no válida"))
        {
            return FraseImpresora(paso, mensaje);
        }

        if (Contiene(mensaje, "certificado digital"))
        {
            return "No se generó el comprobante electrónico: falta el certificado digital en esta PC.";
        }

        Match columna = ColumnaDesconocida.Match(mensaje);
        if (columna.Success)
        {
            return "No se pudo imprimir el comprobante: la base de datos no tiene el dato \"" + columna.Groups[1].Value
                + "\". Hay que actualizar la base.";
        }

        if (Contiene(mensaje, "unable to connect") || Contiene(mensaje, "no se puede conectar"))
        {
            return "No hay conexión con la base de datos o con el servidor.";
        }

        if (Contiene(mensaje, "timeout") || Contiene(mensaje, "tiempo de espera"))
        {
            return "La operación tardó demasiado y se canceló.";
        }

        return null;
    }

    private static string FraseImpresora(string paso, string mensaje)
    {
        Match documento = Impresion.Match(mensaje);
        if (!documento.Success)
        {
            return "No se pudo imprimir: la impresora configurada no existe en esta PC.";
        }

        string que = documento.Groups[1].Value.ToLowerInvariant();
        string numero = documento.Groups[2].Value;
        if (que == "despacho")
        {
            return "El despacho " + numero + " se creó, pero no se pudo imprimir: la impresora configurada no existe en esta PC.";
        }

        return "No se pudo imprimir el comprobante " + numero + ": la impresora configurada no existe en esta PC.";
    }

    private static string PorPaso(string paso, string mensaje)
    {
        string que = QuePaso(paso);
        string primera = PrimeraLinea(mensaje);
        return string.IsNullOrEmpty(primera) ? "No se pudo completar: " + que + "." : "No se pudo completar " + que + ": " + primera;
    }

    private static string QuePaso(string paso)
    {
        string p = (paso ?? string.Empty).ToLowerInvariant();
        if (p.Contains("despacho"))
        {
            return "el despacho";
        }

        if (p.Contains("barras"))
        {
            return "el código de barras";
        }

        if (p.Contains("electr"))
        {
            return "el comprobante electrónico";
        }

        if (p.Contains("imprimir") || p.Contains("comprobante"))
        {
            return "la impresión del comprobante";
        }

        return "un paso posterior al guardado";
    }

    private static string PrimeraLinea(string texto)
    {
        string limpio = (texto ?? string.Empty).Replace("\r", "\n").Trim();
        int corte = limpio.IndexOf('\n');
        return (corte < 0 ? limpio : limpio.Substring(0, corte)).Trim();
    }

    private static bool Contiene(string texto, string buscado)
    {
        return texto != null && texto.IndexOf(buscado, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static string Recortar(string texto, int maximo)
    {
        return texto.Length > maximo ? texto.Substring(0, maximo - 3) + "..." : texto;
    }
}
