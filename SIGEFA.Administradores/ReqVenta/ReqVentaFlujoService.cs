using System;
using System.Collections.Generic;
using SIGEFA.Administradores.TransferenciaAtencion;
using SIGEFA.Conexion;

namespace SIGEFA.Administradores.ReqVenta;

// Anulación de un requerimiento de venta en UNA transacción (T2e).
// Lee el requerimiento con bloqueo, deja que ReqVentaReglas decida el camino y delega en
// la anulación de pendiente (estado 7) o en la de aprobado con extorno (estado 13).
// Si algo falla, la transacción se revierte completa: no queda nada a medias.
public static class ReqVentaFlujoService
{
    // Señal interna para forzar el rollback: Db.Transaccion confirma cualquier acción que termine
    // sin lanzar, y los subservicios devuelven el fallo como resultado en vez de lanzarlo.
    private sealed class AnulacionRevertidaException : Exception
    {
        public AnulacionRevertidaException(ResultadoAnulacion resultado)
            : base(resultado.Mensaje)
        {
            Resultado = resultado;
        }

        public ResultadoAnulacion Resultado { get; }
    }

    // Pasa los avisos de las anulaciones por el mismo medidor de transferencias (Avance): segundos por paso y,
    // si algo falla, un solo paso en Error y el resto en Pendiente. Los productos sin línea en el diálogo se ignoran.
    private sealed class SeguimientoProgreso : IProgress<PasoOperacion>
    {
        private readonly HashSet<string> _claves = new HashSet<string>(StringComparer.Ordinal);
        private readonly Avance _avance;
        private bool _iniciado;

        public SeguimientoProgreso(IProgress<PasoOperacion> destino, IReadOnlyList<PasoOperacion> pasos)
        {
            var catalogo = new List<PasoOperacion>(pasos ?? ReqVentaTextos.PasosAnulacionConExtorno());
            if (pasos == null)
            {
                catalogo.AddRange(ReqVentaTextos.PasosAnulacionPendiente());
            }

            foreach (PasoOperacion paso in catalogo)
            {
                _claves.Add(paso.Clave);
            }

            _avance = new Avance(destino, catalogo, unSoloError: true);
        }

        // El Error de cada anulación se omite: Fallar marca el paso en curso con el motivo final.
        public void Report(PasoOperacion paso)
        {
            if (paso == null || !_claves.Contains(paso.Clave))
            {
                return;
            }

            switch (paso.Estado)
            {
                case EstadoPaso.EnCurso:
                    _iniciado = true;
                    _avance.Iniciar(paso.Clave);
                    break;
                case EstadoPaso.Listo:
                    _avance.Terminar(paso.Clave);
                    break;
            }
        }

        public void Fallar(string motivo)
        {
            if (!_iniciado)
            {
                Report(ReqVentaTextos.Paso(ReqVentaTextos.ComprobarRequerimiento, EstadoPaso.EnCurso));
            }

            _avance.Fallar(motivo);
        }
    }

    // Anula el requerimiento contra la base configurada. Confirma solo si todo salió bien.
    public static ResultadoAnulacion Anular(int codReq, int codUser)
    {
        return Anular(codReq, codUser, null);
    }

    // Anula informando cada paso al progreso (puede ser null). "Guardar todo" queda Listo solo cuando la
    // transacción ya confirmó. pasos es la lista que muestra el diálogo; sin ella se usa la lista sin productos.
    public static ResultadoAnulacion Anular(int codReq, int codUser, IProgress<PasoOperacion> progreso, IReadOnlyList<PasoOperacion> pasos = null)
    {
        return Anular(codReq, codUser, BuscarUsuario, Db.Transaccion<ResultadoAnulacion>, ReqVentaRegistroErrores.Registrar, progreso, pasos);
    }

    // Login del usuario (columna usuario.usuario) por su código real, usuario.codUsuario. No confundir con la columna
    // usuario.codUser, que es otro dato y devolvería a otra persona. Devuelve null si no existe.
    internal static string BuscarUsuario(int codUser)
    {
        Dictionary<string, object> fila = Db.Consultar(
            "SELECT usuario FROM usuario WHERE codUsuario = @id",
            new { id = codUser }).First();
        if (fila == null)
        {
            return null;
        }

        return fila.Valor<string>("usuario");
    }

    // Variante con el buscador de usuario, el ejecutor de transacción y el registrador inyectados (pruebas).
    // El buscador solo se invoca al registrar un fallo. El ejecutor debe confirmar si la acción termina y revertir
    // si lanza, igual que Db.Transaccion.
    public static ResultadoAnulacion Anular(
        int codReq,
        int codUser,
        Func<int, string> buscarUsuario,
        Func<Func<IConsultor, ResultadoAnulacion>, ResultadoAnulacion> transaccion,
        Action<string> registrar,
        IProgress<PasoOperacion> progreso = null,
        IReadOnlyList<PasoOperacion> pasos = null)
    {
        SeguimientoProgreso seguimiento = new SeguimientoProgreso(progreso, pasos);
        if (transaccion == null)
        {
            return FalloConPaso(seguimiento, "El ejecutor de la transacción es obligatorio.");
        }

        if (codReq <= 0)
        {
            return FalloConPaso(seguimiento, "El requerimiento debe ser mayor que cero.");
        }

        if (codUser <= 0)
        {
            return FalloConPaso(seguimiento, "Debe indicar el usuario que solicita la anulación.");
        }

        ResultadoAnulacion resultado = EjecutarRevirtiendoSiFalla(codReq, codUser, transaccion, seguimiento);
        if (!resultado.Ok)
        {
            resultado = Fallo(resultado.Mensaje.TrimEnd() + " No se guardó nada.");
        }

        if (resultado.Ok)
        {
            seguimiento.Report(ReqVentaTextos.Paso(ReqVentaTextos.Confirmar, EstadoPaso.Listo));
        }
        else
        {
            seguimiento.Fallar(resultado.Mensaje);
            Registrar(registrar, codReq, DescribirUsuario(codUser, buscarUsuario), resultado.Mensaje);
        }

        return resultado;
    }

    // Corre la anulación y traduce cualquier fallo, devuelto o lanzado, en un resultado fallido
    // dejando la transacción revertida.
    private static ResultadoAnulacion EjecutarRevirtiendoSiFalla(
        int codReq,
        int codUser,
        Func<Func<IConsultor, ResultadoAnulacion>, ResultadoAnulacion> transaccion,
        IProgress<PasoOperacion> progreso)
    {
        try
        {
            return transaccion(tx => AnularConfirmando(tx, codReq, codUser, progreso));
        }
        catch (AnulacionRevertidaException revertida)
        {
            return revertida.Resultado;
        }
        catch (Exception ex)
        {
            return Fallo("No se pudo anular el requerimiento " + codReq + ": " + MensajeConCausa(ex));
        }
    }

    // Acción que corre dentro de la transacción: si el resultado es fallido, lanza para forzar el rollback.
    private static ResultadoAnulacion AnularConfirmando(IConsultor consultor, int codReq, int codUser, IProgress<PasoOperacion> progreso)
    {
        ResultadoAnulacion resultado = AnularEn(consultor, codReq, codUser, progreso);
        if (!resultado.Ok)
        {
            throw new AnulacionRevertidaException(resultado);
        }

        // Al salir de aquí el ejecutor confirma la transacción.
        progreso.Report(ReqVentaTextos.Paso(ReqVentaTextos.Confirmar, EstadoPaso.EnCurso));
        return resultado;
    }

    // Decide el camino con el estado leído (FOR UPDATE) y delega. No confirma ni revierte.
    // Reenvía el progreso a la anulación elegida, que informa sus pasos dentro de la transacción.
    public static ResultadoAnulacion AnularEn(IConsultor consultor, int codReq, int codUser, IProgress<PasoOperacion> progreso = null)
    {
        Dictionary<string, object> requerimiento = ReqVentaConsultas.ObtenerRequerimiento(consultor, codReq, true);
        if (requerimiento == null)
        {
            return Fallo("El requerimiento " + codReq + " no existe.");
        }

        int tipoReq = requerimiento.Valor<int>("tipo_req");
        int estado = requerimiento.Valor<int>("estado");
        DecisionAnulacion decision = ReqVentaReglas.Evaluar(tipoReq, estado);
        switch (decision.Accion)
        {
            case AccionAnulacion.AnularPendiente:
                return ReqVentaAnulacionPendiente.AnularPendiente(consultor, codReq, codUser, progreso);
            case AccionAnulacion.AnularConExtorno:
                return ReqVentaAnulacionConExtorno.AnularConExtorno(consultor, codReq, codUser, progreso);
            default:
                return Fallo(decision.Motivo);
        }
    }

    // Usuario para la bitácora. Si no hay buscador, la búsqueda falla (por ejemplo, la base no responde) o no
    // devuelve nada, se registra el código: la bitácora nunca se pierde ni queda con el usuario en blanco.
    private static string DescribirUsuario(int codUser, Func<int, string> buscarUsuario)
    {
        string usuario = null;
        if (buscarUsuario != null)
        {
            try
            {
                usuario = buscarUsuario(codUser);
            }
            catch
            {
                // Un fallo al buscar el nombre no debe impedir registrar el fallo de la anulación.
            }
        }

        if (string.IsNullOrWhiteSpace(usuario))
        {
            return "código " + codUser;
        }

        return usuario.Trim();
    }

    private static void Registrar(Action<string> registrar, int codReq, string usuario, string mensaje)
    {
        if (registrar == null)
        {
            return;
        }

        try
        {
            registrar("Anulación de requerimiento | Req: " + codReq + " | Usuario: " + usuario + " | " + mensaje);
        }
        catch
        {
            // Un registrador defectuoso no debe ocultar el resultado de la anulación.
        }
    }

    // Une el tipo y el mensaje de la excepción con los de sus causas internas.
    private static string MensajeConCausa(Exception ex)
    {
        List<string> partes = new List<string>();
        Exception actual = ex;
        while (actual != null)
        {
            partes.Add(actual.GetType().Name + ": " + actual.Message);
            actual = actual.InnerException;
        }

        return string.Join(" <- ", partes.ToArray());
    }

    // Fallo antes de abrir la transacción: también queda marcado en el diálogo.
    private static ResultadoAnulacion FalloConPaso(SeguimientoProgreso seguimiento, string mensaje)
    {
        seguimiento.Fallar(mensaje);
        return Fallo(mensaje);
    }

    private static ResultadoAnulacion Fallo(string mensaje)
    {
        return new ResultadoAnulacion(false, mensaje);
    }
}
