using System;
using System.Collections.Generic;
using SIGEFA.Conexion;

namespace SIGEFA.Administradores.VentaCierreBitacora;

// Guarda en la bitácora los pasos posteriores al guardado de la venta, con el mensaje completo de cada
// advertencia. Usa IConsultor (en la app, una conexión aparte en autocommit). Funciona con o sin las columnas
// nuevas de la migración (detalle_completo, resultado ADVERTENCIA, advertencias): si faltan, guarda lo que
// cabe en las columnas viejas. No captura excepciones: quien lo llama decide (el cierre nunca se interrumpe).
public sealed class BitacoraPosteriores
{
    public const int TopeDetalle = 300;

    private const string SqlCapacidades =
        "SELECT " +
        "(SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() " +
        "AND table_name = 'venta_cierre_log_evento' AND column_name = 'detalle_completo') AS tieneCompleto, " +
        "(SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() " +
        "AND table_name = 'venta_cierre_log_evento' AND column_name = 'resultado' AND column_type LIKE '%ADVERTENCIA%') AS tieneAdvertencia, " +
        "(SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() " +
        "AND table_name = 'venta_cierre_log' AND column_name = 'advertencias') AS tieneContador";

    private const string SqlSiguienteOrden =
        "SELECT IFNULL(MAX(orden), 0) + 1 AS siguiente FROM venta_cierre_log_evento WHERE log_id = @logId";

    private readonly IConsultor _consultor;

    public BitacoraPosteriores(IConsultor consultor)
    {
        if (consultor == null)
        {
            throw new ArgumentNullException(nameof(consultor));
        }

        _consultor = consultor;
    }

    // Anota los pasos en la bitácora del intento logId. Devuelve cuántas advertencias se guardaron.
    public int Registrar(long logId, IReadOnlyList<PasoPosteriorBitacora> pasos)
    {
        if (logId <= 0 || pasos == null || pasos.Count == 0)
        {
            return 0;
        }

        Capacidades capacidades = LeerCapacidades();
        int orden = Entero(_consultor.Consultar(SqlSiguienteOrden, Parametros("logId", logId)).First(), "siguiente", 1);
        int advertencias = 0;
        foreach (PasoPosteriorBitacora paso in pasos)
        {
            Insertar(logId, orden++, paso, capacidades);
            if (paso.Estado == EstadoPosterior.Advertencia)
            {
                advertencias++;
            }
        }

        if (advertencias > 0 && capacidades.TieneContador)
        {
            _consultor.Ejecutar(
                "UPDATE venta_cierre_log SET advertencias = IFNULL(advertencias, 0) + @n WHERE id = @logId",
                Parametros("n", advertencias, "logId", logId));
        }

        return advertencias;
    }

    private void Insertar(long logId, int orden, PasoPosteriorBitacora paso, Capacidades capacidades)
    {
        string resultado = TextoDeResultado(paso.Estado, capacidades.TieneAdvertencia);
        string detalle = Detalle(paso, capacidades.TieneAdvertencia);
        var parametros = Parametros(
            "logId", logId,
            "orden", orden,
            "hora", paso.Hora,
            "paso", Recortar(paso.Paso, 40),
            "resultado", resultado,
            "duracionMs", paso.DuracionMs.HasValue ? (object)paso.DuracionMs.Value : DBNull.Value,
            "detalle", string.IsNullOrEmpty(detalle) ? (object)DBNull.Value : detalle);

        if (capacidades.TieneCompleto)
        {
            parametros["completo"] = string.IsNullOrEmpty(paso.DetalleCompleto) ? (object)DBNull.Value : paso.DetalleCompleto;
            _consultor.Ejecutar(
                "INSERT INTO venta_cierre_log_evento (log_id, orden, hora, paso, resultado, duracion_ms, detalle, detalle_completo) " +
                "VALUES (@logId, @orden, @hora, @paso, @resultado, @duracionMs, @detalle, @completo)",
                parametros);
            return;
        }

        _consultor.Ejecutar(
            "INSERT INTO venta_cierre_log_evento (log_id, orden, hora, paso, resultado, duracion_ms, detalle) " +
            "VALUES (@logId, @orden, @hora, @paso, @resultado, @duracionMs, @detalle)",
            parametros);
    }

    // Sin el valor ADVERTENCIA en la columna, el aviso se marca en el texto para no perderlo.
    private static string Detalle(PasoPosteriorBitacora paso, bool tieneAdvertencia)
    {
        string prefijo = string.Empty;
        if (paso.Estado == EstadoPosterior.Advertencia && !tieneAdvertencia)
        {
            prefijo = "ADVERTENCIA: ";
        }
        else if (paso.Estado == EstadoPosterior.Omitido)
        {
            prefijo = "Omitido: ";
        }

        return Recortar(prefijo + paso.Resumen, TopeDetalle);
    }

    private static string TextoDeResultado(EstadoPosterior estado, bool tieneAdvertencia)
    {
        switch (estado)
        {
            case EstadoPosterior.Ok:
                return "OK";
            case EstadoPosterior.Advertencia:
                return tieneAdvertencia ? "ADVERTENCIA" : "INFO";
            default:
                return "INFO";
        }
    }

    private Capacidades LeerCapacidades()
    {
        Dictionary<string, object> fila = _consultor.Consultar(SqlCapacidades).First();
        return new Capacidades
        {
            TieneCompleto = Entero(fila, "tieneCompleto", 0) > 0,
            TieneAdvertencia = Entero(fila, "tieneAdvertencia", 0) > 0,
            TieneContador = Entero(fila, "tieneContador", 0) > 0,
        };
    }

    private sealed class Capacidades
    {
        public bool TieneCompleto;
        public bool TieneAdvertencia;
        public bool TieneContador;
    }

    private static int Entero(Dictionary<string, object> fila, string clave, int porDefecto)
    {
        object valor;
        if (fila == null || !fila.TryGetValue(clave, out valor) || valor == null || valor == DBNull.Value)
        {
            return porDefecto;
        }

        return Convert.ToInt32(valor);
    }

    private static string Recortar(string texto, int maximo)
    {
        string limpio = texto ?? string.Empty;
        return limpio.Length > maximo ? limpio.Substring(0, maximo) : limpio;
    }

    private static Dictionary<string, object> Parametros(params object[] pares)
    {
        var parametros = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pares.Length; i += 2)
        {
            parametros[(string)pares[i]] = pares[i + 1];
        }

        return parametros;
    }
}
