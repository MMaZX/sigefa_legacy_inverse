using System;

namespace SIGEFA.Administradores.VentaCierreBitacora;

// Cómo terminó un paso posterior al guardado (despacho, código de barras, comprobante, impresión).
public enum EstadoPosterior
{
    Ok = 0,
    Advertencia = 1,
    Omitido = 2
}

// Un paso posterior al guardado para la bitácora. La venta ya estaba confirmada: esto solo se anota,
// nunca cambia el resultado del cierre.
public sealed class PasoPosteriorBitacora
{
    public PasoPosteriorBitacora(
        string paso, EstadoPosterior estado, DateTime hora, int? duracionMs,
        int? codPedido, string resumen, string detalleCompleto)
    {
        Paso = paso ?? string.Empty;
        Estado = estado;
        Hora = hora;
        DuracionMs = duracionMs;
        CodPedido = codPedido;
        Resumen = resumen ?? string.Empty;
        DetalleCompleto = detalleCompleto ?? string.Empty;
    }

    // Nombre estable del paso (por ejemplo crearDespacho).
    public string Paso { get; }

    public EstadoPosterior Estado { get; }

    public DateTime Hora { get; }

    public int? DuracionMs { get; }

    // Pedido al que pertenece; nulo si el paso es de toda la orden (se guarda en la bitácora de cada pedido).
    public int? CodPedido { get; }

    // Frase corta y entendible (va en la columna detalle, hasta 300 caracteres).
    public string Resumen { get; }

    // Mensaje completo y técnico, sin recortar (va en detalle_completo cuando la columna existe).
    public string DetalleCompleto { get; }
}
