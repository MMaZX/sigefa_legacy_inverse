using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using SIGEFA.Administradores.VentaCierre;
using SIGEFA.Administradores.VentaCierreBitacora;
using SIGEFA.Entidades;

// Diálogo modal tipo lista de tareas para el cierre de una venta en la ruta nueva.
// Ejecuta la orden transaccional en segundo plano y luego las acciones posteriores
// en el hilo de interfaz de usuario.
// Soporta 1 o N bloques en una sola transacción atómica sin bloquear el diálogo.
namespace SIGEFA.Formularios;

public partial class frmVentaCierreProgreso : Form
{
    // Servicio que ejecuta la orden transaccional.
    private readonly VentaCierreService servicio;

    // Bloques de la orden (un bloque = un almacén), en el orden a ejecutar.
    private readonly IList<VentaCierreDatosBloque> bloques;

    // Acciones posteriores al guardado en base de datos (nombre + delegado asincrónico).
    private readonly IList<VentaCierrePostAccion> accionesPostCierre;

    // Pasos transaccionales en orden de ejecución.
    private readonly VentaCierrePaso[] pasosOrdenados;

    // Pasos posteriores al guardado en orden de ejecución por defecto.
    private readonly VentaCierrePostPaso[] postPasosOrdenados;

    // Acumulador de todos los errores ocurridos en las etapas posteriores.
    private readonly List<ErrorPaso> erroresPostCierre;

    // Color ámbar para resaltar pasos con advertencias en la interfaz.
    private static readonly Color ColorAmbar = Color.FromArgb(204, 102, 0);

    // Indica si todos los procesos terminaron (éxito, advertencia o error).
    private bool terminado;

    // Segundos por paso y tiempo total: cada fila arranca su reloj cuando pasa a "En curso" y lo detiene al terminar.
    private readonly Dictionary<int, Stopwatch> relojesFila = new Dictionary<int, Stopwatch>();
    private readonly Stopwatch relojTotal = new Stopwatch();
    private ColumnHeader colTiempo;
    private bool filaTotalAgregada;

    // Cómo terminó cada paso posterior al guardado, para anotarlo en la bitácora con el mensaje completo.
    private readonly List<PasoPosteriorBitacora> pasosPosteriores = new List<PasoPosteriorBitacora>();
    private bool posterioresRegistrados;

    // Último bloque reportado, para control de avance.
    private int ultimoBloqueVisto;

    // Detalle completo del error o advertencias para mostrar y copiar al portapapeles.
    private string detalleError;

    // Resultados de los bloques confirmados (vacío si la transacción falló).
    private IList<VentaCierreResultado> resultadosObtenidos;

    // Constructor que recibe servicio y bloques de venta (sin acciones posteriores).
    public frmVentaCierreProgreso(VentaCierreService servicio, IList<VentaCierreDatosBloque> bloques)
        : this(servicio, bloques, null)
    {
    }

    // Constructor que recibe servicio, bloques y la lista de acciones posteriores al guardado.
    public frmVentaCierreProgreso(
        VentaCierreService servicio,
        IList<VentaCierreDatosBloque> bloques,
        IList<VentaCierrePostAccion> accionesPostCierre)
    {
        if (servicio == null)
        {
            throw new ArgumentNullException("servicio");
        }
        if (bloques == null || bloques.Count == 0)
        {
            throw new ArgumentException("La orden debe contener al menos un bloque de venta.", "bloques");
        }

        this.servicio = servicio;
        this.bloques = bloques;
        this.accionesPostCierre = accionesPostCierre != null
            ? new List<VentaCierrePostAccion>(accionesPostCierre)
            : new List<VentaCierrePostAccion>();

        this.pasosOrdenados = new VentaCierrePaso[]
        {
            VentaCierrePaso.abrirTransaccion,
            VentaCierrePaso.bloquearSerie,
            VentaCierrePaso.bloquearStock,
            VentaCierrePaso.guardarCabecera,
            VentaCierrePaso.guardarDetalle,
            VentaCierrePaso.reservarNotaCredito,
            VentaCierrePaso.guardarPago,
            VentaCierrePaso.confirmar
        };

        this.postPasosOrdenados = new VentaCierrePostPaso[]
        {
            VentaCierrePostPaso.crearDespacho,
            VentaCierrePostPaso.guardarCodigoBarras,
            VentaCierrePostPaso.generarComprobanteElectronico,
            VentaCierrePostPaso.imprimirComprobante
        };

        this.erroresPostCierre = new List<ErrorPaso>();
        this.terminado = false;
        this.ultimoBloqueVisto = 0;
        this.detalleError = string.Empty;
        this.resultadosObtenidos = new List<VentaCierreResultado>();

        InitializeComponent();
        agregarColumnaTiempo();
        inicializarListaPasos();
        btnCerrar.Enabled = false;
        btnCopiar.Enabled = false;
        txtError.Visible = false;
    }

    // Resultados de la orden (un resultado por cada bloque confirmado).
    public IList<VentaCierreResultado> resultados
    {
        get { return resultadosObtenidos; }
    }

    // Indica si la venta fue confirmada en base de datos. Las advertencias posteriores no alteran este valor.
    public bool fueExitoso { get; private set; }

    // Lista de incidencias acumuladas en los pasos posteriores.
    public IList<ErrorPaso> erroresPostCierreObtenidos
    {
        get { return erroresPostCierre.AsReadOnly(); }
    }

    // Permite registrar una acción posterior adicional antes de mostrar el diálogo.
    public void registrarAccionPostCierre(VentaCierrePostAccion accion)
    {
        if (accion != null)
        {
            this.accionesPostCierre.Add(accion);
        }
    }

    // Inicia la ejecución al mostrar el diálogo. La etapa transaccional atómica corre en segundo plano;
    // luego, las acciones posteriores se ejecutan en el hilo de UI.
    private async void alMostrar(object sender, EventArgs e)
    {
        Progress<VentaCierreProgreso> progreso = new Progress<VentaCierreProgreso>(alRecibirProgreso);
        relojTotal.Restart();
        try
        {
            IList<VentaCierreResultado> salida = await Task.Run(() => servicio.ejecutarOrdenAtomica(bloques, progreso));
            resultadosObtenidos = salida;
            fueExitoso = true;
        }
        catch (Exception ex)
        {
            alTerminarConError(ex);
            return;
        }

        // Todo lo posterior al Commit va en su propio bloque: un fallo aqui ya no
        // puede marcar la venta como fallida (fueExitoso queda intacto).
        try
        {
            marcarPasosTransaccionales("Listo");

            if (pbItems.Maximum > 0)
            {
                pbItems.Value = pbItems.Maximum;
            }
            lblItems.Text = string.Empty;

            // Ejecuta los pasos posteriores en el hilo de interfaz sin bloquear la ventana
            await ejecutarAccionesPostCierre();
            await registrarPosterioresEnBitacora();

            alTerminarTodo();
        }
        catch (Exception exPosterior)
        {
            alTerminarConAdvertenciaPosterior(exPosterior);
        }
    }

    // Recibe el avance de la etapa transaccional en el hilo de UI.
    private void alRecibirProgreso(VentaCierreProgreso avance)
    {
        if (avance == null)
        {
            return;
        }

        if (avance.bloqueActual != ultimoBloqueVisto)
        {
            ultimoBloqueVisto = avance.bloqueActual;
        }

        if (avance.totalBloques > 1)
        {
            lblEncabezado.Text = "Bloque " + avance.bloqueActual + "/" + avance.totalBloques
                + (!string.IsNullOrEmpty(avance.almacenNombre) ? " (" + avance.almacenNombre + ")" : string.Empty);
        }
        else
        {
            lblEncabezado.Text = "Cerrando venta"
                + (!string.IsNullOrEmpty(avance.almacenNombre) ? " (" + avance.almacenNombre + ")" : "...");
        }

        lblAvance.Text = avance.mensaje;
        marcarPasosHasta(avance.paso, avance.bloqueActual);

        if (avance.totalItems > 0)
        {
            pbItems.Value = 0;
            pbItems.Maximum = avance.totalItems;
            pbItems.Value = Math.Min(Math.Max(avance.itemActual, 0), avance.totalItems);
            lblItems.Text = "Ítem " + avance.itemActual + " de " + avance.totalItems;
        }
        else
        {
            pbItems.Value = 0;
            lblItems.Text = string.Empty;
        }
    }

    // Devuelve la cantidad total de filas dedicadas a la etapa transaccional.
    private int obtenerTotalFilasTransaccionales()
    {
        if (bloques.Count <= 1)
        {
            return pasosOrdenados.Length;
        }

        // 3 globales (abrir, serie, stock) + 4 por cada bloque (cabecera, detalle, nota de crédito, pago) + 1 confirmar
        return 3 + bloques.Count * 4 + 1;
    }

    // Calcula el índice exacto en el ListView para un paso y bloque dado.
    private int obtenerIndiceFilaTransaccional(VentaCierrePaso paso, int bloqueActual)
    {
        if (bloques.Count <= 1)
        {
            return Array.IndexOf(pasosOrdenados, paso);
        }

        int baseBloque = 3 + Math.Max(0, bloqueActual - 1) * 4;

        switch (paso)
        {
            case VentaCierrePaso.abrirTransaccion:
                return 0;
            case VentaCierrePaso.bloquearSerie:
                return 1;
            case VentaCierrePaso.bloquearStock:
                return 2;
            case VentaCierrePaso.guardarCabecera:
                return baseBloque;
            case VentaCierrePaso.guardarDetalle:
                return baseBloque + 1;
            case VentaCierrePaso.reservarNotaCredito:
                return baseBloque + 2;
            case VentaCierrePaso.guardarPago:
                return baseBloque + 3;
            case VentaCierrePaso.confirmar:
                return 3 + bloques.Count * 4;
            default:
                return -1;
        }
    }

    // Ejecuta las acciones posteriores en el hilo de UI de forma secuencial.
    // Un paso con incidencias queda en Advertencia y NUNCA interrumpe los pasos siguientes ni anula la venta.
    private async Task ejecutarAccionesPostCierre()
    {
        lblEncabezado.Text = "Procesando tareas posteriores al guardado...";
        int offsetPost = obtenerTotalFilasTransaccionales();

        int totalAcciones = accionesPostCierre != null && accionesPostCierre.Count > 0
            ? accionesPostCierre.Count
            : postPasosOrdenados.Length;

        for (int i = 0; i < totalAcciones; i++)
        {
            int filaIndice = offsetPost + i;
            if (filaIndice >= lvwPasos.Items.Count)
            {
                break;
            }

            ListViewItem fila = lvwPasos.Items[filaIndice];
            VentaCierrePostAccion accion = (accionesPostCierre != null && i < accionesPostCierre.Count)
                ? accionesPostCierre[i]
                : null;

            if (accion == null || accion.ejecutar == null)
            {
                actualizarFilaPost(fila, "Omitido", null, Color.Gray);
                continue;
            }

            actualizarFilaPost(fila, "En curso", null, Color.Blue);
            lblAvance.Text = accion.nombre + "...";

            VentaCierrePostEjecucion ejecucion = new VentaCierrePostEjecucion(accion.paso);
            inyectarContextoNegocio(ejecucion, accion);

            DateTime horaPaso = DateTime.Now;
            Stopwatch relojPaso = Stopwatch.StartNew();
            try
            {
                await accion.ejecutar(ejecucion);
            }
            catch (Exception ex)
            {
                ejecucion.agregarError(ex);
            }
            relojPaso.Stop();
            escribirSegundos(fila, relojPaso.Elapsed.TotalSeconds);
            anotarPasoPosterior(accion, ejecucion, horaPaso, (int)relojPaso.ElapsedMilliseconds);

            if (ejecucion.omitido)
            {
                string detalle = !string.IsNullOrEmpty(ejecucion.detalleOmitido)
                    ? ejecucion.detalleOmitido
                    : "sin requerimiento";
                actualizarFilaPost(fila, "Omitido", detalle, Color.Gray);
            }
            else if (ejecucion.errores != null && ejecucion.errores.Count > 0)
            {
                // Registrar en log local y acumular para el botón Copiar detalle
                VentaCierreRegistroErrores.registrarErroresPaso(ejecucion.errores);
                erroresPostCierre.AddRange(ejecucion.errores);

                string primerErrorResumido = resumirPrimerError(ejecucion.errores[0]);
                actualizarFilaPost(fila, "Advertencia", primerErrorResumido, ColorAmbar);
            }
            else
            {
                actualizarFilaPost(fila, "Listo", null, Color.DarkGreen);
            }
        }
    }

    // Guarda cómo terminó el paso posterior para la bitácora: frase corta y entendible en el resumen y el mensaje
    // completo (con tipo, causa, contexto y pila) en el detalle completo.
    private void anotarPasoPosterior(
        VentaCierrePostAccion accion, VentaCierrePostEjecucion ejecucion, DateTime hora, int duracionMs)
    {
        string nombre = accion.paso.ToString();
        if (ejecucion.omitido)
        {
            string motivo = !string.IsNullOrEmpty(ejecucion.detalleOmitido) ? ejecucion.detalleOmitido : "sin requerimiento";
            pasosPosteriores.Add(new PasoPosteriorBitacora(nombre, EstadoPosterior.Omitido, hora, duracionMs, null, motivo, null));
            return;
        }
        if (ejecucion.errores == null || ejecucion.errores.Count == 0)
        {
            pasosPosteriores.Add(new PasoPosteriorBitacora(nombre, EstadoPosterior.Ok, hora, duracionMs, null, null, null));
            return;
        }
        foreach (ErrorPaso error in ejecucion.errores)
        {
            int codPedido;
            int? pedido = int.TryParse(error.pedido, out codPedido) && codPedido > 0 ? codPedido : (int?)null;
            pasosPosteriores.Add(new PasoPosteriorBitacora(
                nombre, EstadoPosterior.Advertencia, error.hora, duracionMs, pedido,
                MensajesAmigablesCierre.Resumir(error.paso, error.tipoExcepcion, error.mensaje),
                error.obtenerDetalleFormateado()));
        }
    }

    // Anota los pasos posteriores en la bitácora (una sola vez). Nunca lanza ni cambia el resultado de la venta.
    private async Task registrarPosterioresEnBitacora()
    {
        if (posterioresRegistrados)
        {
            return;
        }
        posterioresRegistrados = true;
        VentaCierreServiceConBitacora conBitacora = servicio as VentaCierreServiceConBitacora;
        if (conBitacora == null || pasosPosteriores.Count == 0)
        {
            return;
        }
        List<PasoPosteriorBitacora> copia = new List<PasoPosteriorBitacora>(pasosPosteriores);
        try
        {
            await Task.Run(() => conBitacora.RegistrarPosteriores(copia));
        }
        catch (Exception)
        {
            // El aviso ya quedó en el log local de errores; la bitácora no debe molestar.
        }
    }

    // Asocia datos de negocio conocidos al contexto del paso posterior.
    private void inyectarContextoNegocio(VentaCierrePostEjecucion ejecucion, VentaCierrePostAccion accion)
    {
        if (resultadosObtenidos != null && resultadosObtenidos.Count > 0)
        {
            VentaCierreResultado primerRes = resultadosObtenidos[0];
            ejecucion.facturaId = primerRes.facturaVentaId.ToString();
            ejecucion.serieNumero = primerRes.numeroDocumento;
            // VentaCierreResultado no lleva el nombre del almacen: se toma del primer
            // bloque (con varios documentos el contexto fino por documento queda pendiente).
            ejecucion.almacen = (bloques != null && bloques.Count > 0 && bloques[0] != null)
                ? bloques[0].almacenNombre
                : null;
        }

        if (bloques != null && bloques.Count > 0 && bloques[0].venta != null)
        {
            clsFacturaVenta v = bloques[0].venta;
            if (string.IsNullOrEmpty(ejecucion.pedido) && v.CodPedido > 0)
            {
                ejecucion.pedido = v.CodPedido.ToString();
            }
            if (string.IsNullOrEmpty(ejecucion.usuario) && v.CodUser > 0)
            {
                ejecucion.usuario = v.CodUser.ToString();
            }
        }
    }

    // Actualiza el estado visual, color y texto de detalle de una fila posterior.
    private void actualizarFilaPost(ListViewItem fila, string estado, string detalle, Color color)
    {
        fila.UseItemStyleForSubItems = false;
        fila.SubItems[1].Text = estado;
        fila.SubItems[1].ForeColor = color;
        fila.SubItems[2].Text = detalle ?? string.Empty;

        if (estado == "Advertencia")
        {
            fila.ForeColor = color;
            fila.SubItems[2].ForeColor = color;
        }
        else
        {
            fila.ForeColor = SystemColors.WindowText;
            fila.SubItems[2].ForeColor = SystemColors.WindowText;
        }
    }

    // Obtiene una síntesis en una sola línea del primer error de un paso.
    private static string resumirPrimerError(ErrorPaso error)
    {
        if (error == null)
        {
            return "Error";
        }

        string texto = !string.IsNullOrEmpty(error.mensaje) ? error.mensaje : error.tipoExcepcion;
        if (string.IsNullOrEmpty(texto))
        {
            return "No se pudo completar este paso.";
        }

        return MensajesAmigablesCierre.Resumir(error.paso, error.tipoExcepcion, texto)
            .Replace("\r", " ").Replace("\n", " ").Trim();
    }

    // Marca como listos los pasos anteriores al actual y el actual como en curso.
    // Adaptado para manejar pasos repetidos por bloque cuando totalBloques > 1.
    private void marcarPasosHasta(VentaCierrePaso pasoActual, int bloqueActual)
    {
        int filaIndiceActual = obtenerIndiceFilaTransaccional(pasoActual, bloqueActual);
        if (filaIndiceActual < 0)
        {
            return;
        }

        int totalFilasTrans = obtenerTotalFilasTransaccionales();

        for (int i = 0; i < totalFilasTrans; i++)
        {
            string estado;
            Color color;
            if (i < filaIndiceActual)
            {
                estado = "Listo";
                color = Color.DarkGreen;
            }
            else if (i == filaIndiceActual)
            {
                estado = "En curso";
                color = Color.Blue;
            }
            else
            {
                estado = "Pendiente";
                color = SystemColors.WindowText;
            }

            lvwPasos.Items[i].UseItemStyleForSubItems = false;
            lvwPasos.Items[i].SubItems[1].Text = estado;
            lvwPasos.Items[i].SubItems[1].ForeColor = color;
            actualizarTiempoFila(i, estado);
        }
    }

    // Arranca el reloj de la fila al pasar a "En curso" y lo detiene (mostrando los segundos) al terminar.
    private void actualizarTiempoFila(int indice, string estado)
    {
        if (estado == "En curso")
        {
            if (!relojesFila.ContainsKey(indice))
            {
                relojesFila[indice] = Stopwatch.StartNew();
            }
            return;
        }
        if (estado == "Pendiente")
        {
            return;
        }
        detenerRelojFila(indice);
    }

    private void detenerRelojFila(int indice)
    {
        Stopwatch reloj;
        if (!relojesFila.TryGetValue(indice, out reloj) || !reloj.IsRunning)
        {
            return;
        }
        reloj.Stop();
        escribirSegundos(lvwPasos.Items[indice], reloj.Elapsed.TotalSeconds);
    }

    private static void escribirSegundos(ListViewItem fila, double segundos)
    {
        while (fila.SubItems.Count < 4)
        {
            fila.SubItems.Add(string.Empty);
        }
        fila.SubItems[3].Text = segundos.ToString("0.00", CultureInfo.CurrentCulture) + " s";
    }

    // Columna "Seg." entre Estado y Detalle; el diálogo se ensancha para que Detalle no pierda espacio.
    private void agregarColumnaTiempo()
    {
        const int anchoExtra = 100;
        colTiempo = new ColumnHeader { Text = "Seg.", Width = 60, TextAlign = HorizontalAlignment.Right };
        lvwPasos.Columns.Add(colTiempo);
        colTiempo.DisplayIndex = 2;
        ClientSize = new Size(ClientSize.Width + anchoExtra, ClientSize.Height);
        lvwPasos.Width += anchoExtra;
        colDetalle.Width += 20;
        lblEncabezado.Width += anchoExtra;
        lblAvance.Width += anchoExtra;
        lblItems.Width += anchoExtra;
        pbItems.Width += anchoExtra;
        txtError.Width += anchoExtra;
        btnCerrar.Left += anchoExtra;
    }

    // Última fila: segundos que tardó todo, desde que empezó hasta que terminó (incluye el guardado y lo posterior).
    private void agregarFilaTiempoTotal()
    {
        if (filaTotalAgregada)
        {
            return;
        }
        filaTotalAgregada = true;
        relojTotal.Stop();
        ListViewGroup resumen = new ListViewGroup("grpResumen", "Resumen");
        lvwPasos.Groups.Add(resumen);
        ListViewItem total = new ListViewItem("Tiempo total");
        total.Group = resumen;
        total.Font = new Font(lvwPasos.Font, FontStyle.Bold);
        total.SubItems.Add(string.Empty);
        total.SubItems.Add(string.Empty);
        total.SubItems.Add(relojTotal.Elapsed.TotalSeconds.ToString("0.00", CultureInfo.CurrentCulture) + " s");
        lvwPasos.Items.Add(total);
        total.EnsureVisible();
    }

    // Actualiza todos los pasos transaccionales al estado indicado.
    private void marcarPasosTransaccionales(string estado)
    {
        Color color = estado == "Listo" ? Color.DarkGreen : SystemColors.WindowText;
        int totalFilasTrans = obtenerTotalFilasTransaccionales();
        for (int i = 0; i < totalFilasTrans; i++)
        {
            lvwPasos.Items[i].UseItemStyleForSubItems = false;
            lvwPasos.Items[i].SubItems[1].Text = estado;
            lvwPasos.Items[i].SubItems[1].ForeColor = color;
            actualizarTiempoFila(i, estado);
        }
    }

    // Configura la lista dividida en dos secciones: Guardar en base de datos y Después de guardar.
    // Con 1 bloque se muestra idéntico al diálogo original; con N bloques desglosa por almacén.
    private void inicializarListaPasos()
    {
        lvwPasos.Items.Clear();
        lvwPasos.Groups.Clear();

        ListViewGroup grpTransaccional = new ListViewGroup("grpTransaccional", "Guardar en base de datos");
        ListViewGroup grpPostCierre = new ListViewGroup("grpPostCierre", "Después de guardar");
        lvwPasos.Groups.Add(grpTransaccional);
        lvwPasos.Groups.Add(grpPostCierre);

        if (bloques.Count <= 1)
        {
            foreach (VentaCierrePaso paso in pasosOrdenados)
            {
                ListViewItem fila = new ListViewItem(VentaCierrePasoTexto.obtenerNombre(paso));
                fila.Group = grpTransaccional;
                fila.SubItems.Add("Pendiente");
                fila.SubItems.Add(string.Empty);
                lvwPasos.Items.Add(fila);
            }
        }
        else
        {
            // Pasos globales previos
            ListViewItem fAbrir = new ListViewItem("Abrir transacción");
            fAbrir.Group = grpTransaccional;
            fAbrir.SubItems.Add("Pendiente");
            fAbrir.SubItems.Add(string.Empty);
            lvwPasos.Items.Add(fAbrir);

            ListViewItem fSerie = new ListViewItem("Bloquear series");
            fSerie.Group = grpTransaccional;
            fSerie.SubItems.Add("Pendiente");
            fSerie.SubItems.Add(string.Empty);
            lvwPasos.Items.Add(fSerie);

            ListViewItem fStock = new ListViewItem("Bloquear stock");
            fStock.Group = grpTransaccional;
            fStock.SubItems.Add("Pendiente");
            fStock.SubItems.Add(string.Empty);
            lvwPasos.Items.Add(fStock);

            // Pasos específicos de cada bloque
            for (int k = 0; k < bloques.Count; k++)
            {
                string alm = !string.IsNullOrEmpty(bloques[k].almacenNombre) ? bloques[k].almacenNombre : "Almacén " + (k + 1);

                ListViewItem fVenta = new ListViewItem("Guardar venta (" + alm + ")");
                fVenta.Group = grpTransaccional;
                fVenta.SubItems.Add("Pendiente");
                fVenta.SubItems.Add(string.Empty);
                lvwPasos.Items.Add(fVenta);

                ListViewItem fDetalle = new ListViewItem("Guardar detalle (" + alm + ")");
                fDetalle.Group = grpTransaccional;
                fDetalle.SubItems.Add("Pendiente");
                fDetalle.SubItems.Add(string.Empty);
                lvwPasos.Items.Add(fDetalle);

                ListViewItem fNotaCredito = new ListViewItem("Reservar nota de crédito (" + alm + ")");
                fNotaCredito.Group = grpTransaccional;
                fNotaCredito.SubItems.Add("Pendiente");
                fNotaCredito.SubItems.Add(string.Empty);
                lvwPasos.Items.Add(fNotaCredito);

                ListViewItem fPago = new ListViewItem("Guardar pago (" + alm + ")");
                fPago.Group = grpTransaccional;
                fPago.SubItems.Add("Pendiente");
                fPago.SubItems.Add(string.Empty);
                lvwPasos.Items.Add(fPago);
            }

            // Confirmación única
            ListViewItem fCommit = new ListViewItem("Confirmar");
            fCommit.Group = grpTransaccional;
            fCommit.SubItems.Add("Pendiente");
            fCommit.SubItems.Add(string.Empty);
            lvwPasos.Items.Add(fCommit);
        }

        // Sección Después de guardar (por documento/acción)
        if (accionesPostCierre != null && accionesPostCierre.Count > 0)
        {
            foreach (VentaCierrePostAccion acc in accionesPostCierre)
            {
                ListViewItem fila = new ListViewItem(acc.nombre);
                fila.Group = grpPostCierre;
                fila.SubItems.Add("Pendiente");
                fila.SubItems.Add(string.Empty);
                lvwPasos.Items.Add(fila);
            }
        }
        else
        {
            foreach (VentaCierrePostPaso paso in postPasosOrdenados)
            {
                ListViewItem fila = new ListViewItem(VentaCierrePostPasoTexto.obtenerNombre(paso));
                fila.Group = grpPostCierre;
                fila.SubItems.Add("Pendiente");
                fila.SubItems.Add(string.Empty);
                lvwPasos.Items.Add(fila);
            }
        }

        // Cuarta columna: segundos de cada paso.
        foreach (ListViewItem fila in lvwPasos.Items)
        {
            while (fila.SubItems.Count < 4)
            {
                fila.SubItems.Add(string.Empty);
            }
        }
    }

    // Finaliza todo el ciclo de cierre. Habilita Cerrar y, si hubo advertencias, Copiar detalle.
    private void alTerminarTodo()
    {
        terminado = true;
        btnCerrar.Enabled = true;
        agregarFilaTiempoTotal();

        if (erroresPostCierre.Count > 0)
        {
            lblEncabezado.Text = "Venta guardada con advertencias";
            lblAvance.Text = "La venta se guardó correctamente. Falló algo después de guardar (ver abajo).";

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== QUÉ PASÓ ===");
            sb.AppendLine("La venta se guardó y quedó confirmada. Esto falló DESPUÉS de guardar (la venta no se pierde):");
            sb.AppendLine();
            for (int i = 0; i < erroresPostCierre.Count; i++)
            {
                ErrorPaso error = erroresPostCierre[i];
                sb.AppendLine((i + 1) + ". " + error.paso + ": "
                    + MensajesAmigablesCierre.Resumir(error.paso, error.tipoExcepcion, error.mensaje));
            }

            sb.AppendLine();
            sb.AppendLine("=== DETALLE TÉCNICO (para sistemas) ===");
            sb.AppendLine("Total de advertencias: " + erroresPostCierre.Count);
            sb.AppendLine();

            for (int i = 0; i < erroresPostCierre.Count; i++)
            {
                sb.AppendLine("--------------------------------------------------");
                sb.AppendLine(string.Format("Incidencia {0} de {1}:", i + 1, erroresPostCierre.Count));
                sb.Append(erroresPostCierre[i].obtenerDetalleFormateado());
            }

            detalleError = sb.ToString();
            txtError.Text = detalleError;
            txtError.Visible = true;
            btnCopiar.Enabled = true;
        }
        else
        {
            lblEncabezado.Text = "Venta cerrada correctamente";
            lblAvance.Text = "La orden terminó sin errores.";
            txtError.Visible = false;
            btnCopiar.Enabled = false;
        }

        btnCerrar.Focus();
    }

    // Cierra tras un fallo posterior al Commit (UI o pasos posteriores). La venta ya esta
    // confirmada: se registra, se muestra como advertencia y NUNCA toca fueExitoso.
    private void alTerminarConAdvertenciaPosterior(Exception ex)
    {
        string facturaId = null;
        string serieNumero = null;
        if (resultadosObtenidos != null && resultadosObtenidos.Count > 0)
        {
            facturaId = resultadosObtenidos[0].facturaVentaId.ToString();
            serieNumero = resultadosObtenidos[0].numeroDocumento;
        }
        ErrorPaso errorPosterior = new ErrorPaso("Después de guardar", ex, facturaId, serieNumero);
        VentaCierreRegistroErrores.registrarErrorPaso(errorPosterior);
        erroresPostCierre.Add(errorPosterior);
        pasosPosteriores.Add(new PasoPosteriorBitacora(
            "despuesDeGuardar", EstadoPosterior.Advertencia, errorPosterior.hora, null, null,
            MensajesAmigablesCierre.Resumir(errorPosterior.paso, errorPosterior.tipoExcepcion, errorPosterior.mensaje),
            errorPosterior.obtenerDetalleFormateado()));
        _ = registrarPosterioresEnBitacora();
        agregarFilaTiempoTotal();

        terminado = true;
        lblEncabezado.Text = "Venta guardada con advertencias";
        lblAvance.Text = "La venta se guardó correctamente, pero hubo un problema al mostrar el resultado.";
        detalleError = errorPosterior.obtenerDetalleFormateado();
        txtError.Text = detalleError;
        txtError.Visible = true;
        btnCopiar.Enabled = true;
        btnCerrar.Enabled = true;
        btnCerrar.Focus();
    }

    // Cierra la orden ante un fallo en la etapa transaccional. Omite pasos posteriores y habilita Cerrar y Copiar.
    private void alTerminarConError(Exception ex)
    {
        fueExitoso = false;
        terminado = true;
        foreach (int indice in new List<int>(relojesFila.Keys))
        {
            detenerRelojFila(indice);
        }
        agregarFilaTiempoTotal();

        int offsetPost = obtenerTotalFilasTransaccionales();
        for (int i = offsetPost; i < lvwPasos.Items.Count; i++)
        {
            actualizarFilaPost(lvwPasos.Items[i], "Omitido", "Cancelado por error previo", Color.Gray);
        }

        VentaCierreException errorCierre = ex as VentaCierreException;
        if (errorCierre != null)
        {
            marcarPasoTransaccionalConError(errorCierre.paso, ultimoBloqueVisto > 0 ? ultimoBloqueVisto : 1);
            detalleError = "Paso: " + VentaCierrePasoTexto.obtenerNombre(errorCierre.paso) + "\r\n"
                + "Procedimiento: " + errorCierre.procedimiento + "\r\n"
                + "Ítem: " + (errorCierre.itemIndice.HasValue ? errorCierre.itemIndice.Value.ToString() : "-") + "\r\n"
                + "Producto: " + (errorCierre.productoId.HasValue ? errorCierre.productoId.Value.ToString() : "-") + "\r\n"
                + "Número MySQL: " + errorCierre.mysqlNumero + "\r\n"
                + "SqlState: " + errorCierre.sqlState + "\r\n"
                + "Mensaje MySQL: " + VentaCierreRegistroErrores.enmascararCredenciales(errorCierre.mysqlMensaje) + "\r\n"
                + "Parámetros: " + VentaCierreRegistroErrores.enmascararCredenciales(errorCierre.parametros);
            lblEncabezado.Text = "Error al cerrar la venta";
            lblAvance.Text = errorCierre.Message;
        }
        else
        {
            detalleError = ex != null ? VentaCierreRegistroErrores.enmascararCredenciales(ex.ToString()) : "Error desconocido.";
            lblEncabezado.Text = "Error al cerrar la venta";
            lblAvance.Text = ex != null ? ex.Message : "Error desconocido.";
        }

        txtError.Text = detalleError;
        txtError.Visible = true;
        btnCopiar.Enabled = true;
        btnCerrar.Enabled = true;
        btnCerrar.Focus();
    }

    // Marca como fallido el paso transaccional correspondiente.
    private void marcarPasoTransaccionalConError(VentaCierrePaso paso, int bloqueActual)
    {
        int filaIndice = obtenerIndiceFilaTransaccional(paso, bloqueActual);
        if (filaIndice >= 0 && filaIndice < lvwPasos.Items.Count)
        {
            lvwPasos.Items[filaIndice].UseItemStyleForSubItems = false;
            lvwPasos.Items[filaIndice].SubItems[1].Text = "Error";
            lvwPasos.Items[filaIndice].SubItems[1].ForeColor = Color.Red;
            detenerRelojFila(filaIndice);
        }
    }

    // Copia al portapapeles el detalle completo de incidencias.
    private void alCopiarDetalle(object sender, EventArgs e)
    {
        if (string.IsNullOrEmpty(detalleError))
        {
            return;
        }

        try
        {
            Clipboard.SetText(detalleError);
        }
        catch
        {
            // Si el portapapeles no está disponible, el texto permanece visible en pantalla
        }
    }

    // Cierra el diálogo una vez que todo el proceso ha finalizado.
    private void alCerrarDialogo(object sender, EventArgs e)
    {
        Close();
    }

    // Impide cerrar el formulario antes de que finalicen todas las etapas (cubre X, Alt+F4 y Close()).
    private void alIntentarCerrar(object sender, FormClosingEventArgs e)
    {
        if (!terminado)
        {
            e.Cancel = true;
        }
    }
}
