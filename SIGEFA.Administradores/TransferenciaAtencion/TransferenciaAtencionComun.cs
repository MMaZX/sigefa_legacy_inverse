using System;
using System.Collections.Generic;
using System.Diagnostics;
using SIGEFA.Administradores.ReqVenta;

namespace SIGEFA.Administradores.TransferenciaAtencion;

// Piezas compartidas por los servicios de aceptar, rechazar y generar transferencias.

// Error de negocio (estado inválido, falta de stock): se informa tal cual y revierte la transacción.
internal sealed class AtencionRechazadaException : Exception
{
    public AtencionRechazadaException(string mensaje)
        : base(mensaje)
    {
    }
}

// Lleva el avance de los pasos para el diálogo. Si algo falla, los pasos ya "listos" se muestran de
// nuevo en Pendiente porque la transacción los revirtió.
internal sealed class Avance
{
    private readonly IProgress<PasoOperacion> _progreso;
    private readonly IReadOnlyList<PasoOperacion> _catalogo;
    private readonly List<string> _hechos = new List<string>();
    private readonly Dictionary<string, Stopwatch> _relojes = new Dictionary<string, Stopwatch>();
    private readonly Dictionary<string, double> _segundos = new Dictionary<string, double>();
    private readonly List<string> _abiertos = new List<string>();
    private readonly bool _unSoloError;
    private string _actual;

    // Con unSoloError, los pasos abiertos que no fallaron (el encabezado de un producto) vuelven a Pendiente.
    public Avance(IProgress<PasoOperacion> progreso, IReadOnlyList<PasoOperacion> catalogo, bool unSoloError = false)
    {
        _unSoloError = unSoloError;
        _progreso = progreso;
        _catalogo = catalogo;
    }

    public void Iniciar(string clave)
    {
        _actual = clave;
        _abiertos.Add(clave);
        _relojes[clave] = Stopwatch.StartNew();
        Informar(clave, EstadoPaso.EnCurso, null);
    }

    public void Terminar(string clave)
    {
        _hechos.Add(clave);
        _abiertos.Remove(clave);
        Detener(clave);
        Informar(clave, EstadoPaso.Listo, null);
    }

    public void Fallar(string detalle)
    {
        foreach (string clave in _hechos)
        {
            Informar(clave, EstadoPaso.Pendiente, "Se revirtió: no quedó guardado.");
        }

        if (_unSoloError)
        {
            foreach (string clave in _abiertos)
            {
                if (clave != _actual)
                {
                    Detener(clave);
                    Informar(clave, EstadoPaso.Pendiente, null);
                }
            }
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
