using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;
using SIGEFA.Administradores.Actualizador;

namespace SIGEFA.Formularios;

// Boton "Buscar Actualizaciones" arriba a la derecha, junto a los botones de la ventana.
// Cada 3 minutos busca solo. Si hay una version nueva se pone naranja (rojo si es obligatoria), con un punto de aviso, y
// parpadea suavemente entre dos tonos hasta que se actualice. Si no hay nada, queda en gris suave.
// Al hacer clic busca en el acto o, si ya hay una pendiente, ofrece actualizar.
internal sealed class BotonActualizaciones : Button
{
    private const int IntervaloSondeoMs = 180000;
    private const int PrimeraBusquedaMs = 8000;
    private const int IntervaloParpadeoMs = 650;
    private const int RadioEsquinas = 8;
    private const int MargenDerecho = 170;
    private const int MargenSuperior = 2;

    private readonly System.Windows.Forms.Timer sondeo = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer parpadeo = new System.Windows.Forms.Timer();
    private readonly ToolTip ayuda = new ToolTip();
    private ResultadoConsultaActualizacion ultimo;
    private bool consultando;
    private bool sinLauncher;
    private UrgenciaBotonActualizacion urgencia = UrgenciaBotonActualizacion.Ninguna;
    private bool encima;
    private bool faseAlerta;

    private BotonActualizaciones()
    {
        Text = PresentacionBotonActualizacion.TextoNormal;
        Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Hand;
        TabStop = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(160, 24);
        Padding = new Padding(14, 0, 14, 0);
        sondeo.Interval = PrimeraBusquedaMs;
        parpadeo.Interval = IntervaloParpadeoMs;
        parpadeo.Tick += (emisor, e) =>
        {
            faseAlerta = !faseAlerta;
            Invalidate();
        };
        sondeo.Tick += async (emisor, e) =>
        {
            sondeo.Interval = IntervaloSondeoMs;
            await BuscarAsync(false);
        };
    }

    // Lo deja instalado sobre la ventana principal, con o sin launcher. Sin launcher el boton se ve igual pero no
    // busca solo: al hacer clic explica por que esta copia no puede actualizarse.
    public static void Instalar(Form ventana)
    {
        var boton = new BotonActualizaciones();
        boton.sinLauncher = !ActualizacionCliente.Disponible;
        ventana.Controls.Add(boton);
        boton.Reubicar();
        boton.BringToFront();
        ventana.Resize += (emisor, e) => boton.Reubicar();
        ventana.Shown += (emisor, e) => boton.BringToFront();
        if (boton.sinLauncher)
        {
            boton.ayuda.SetToolTip(boton, TextoSinLauncher);
            return;
        }
        boton.sondeo.Start();
    }

    private const string TextoSinLauncher =
        "Esta copia de SIGEFA no fue abierta desde el launcher, por eso no puede buscar ni instalar actualizaciones.\n\n"
        + "Ábrala con el acceso directo de SIGEFA (el launcher) para recibir las nuevas versiones.";

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        AplicarForma();
        Reubicar();
    }

    // El boton recorta su propia forma redondeada: las esquinas dejan ver lo que hay debajo (la barra del ribbon) en vez de
    // pintarse con un color de fondo que no es el de esa barra.
    private void AplicarForma()
    {
        if (Width <= 0 || Height <= 0)
        {
            return;
        }
        var anterior = Region;
        using (var forma = FormaRedondeada(new Rectangle(0, 0, Width, Height), RadioEsquinas))
        {
            Region = new Region(forma);
        }
        anterior?.Dispose();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        encima = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        encima = false;
        Invalidate();
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (sinLauncher)
        {
            MessageBox.Show(FindForm(), TextoSinLauncher, "Buscar Actualizaciones", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (ultimo != null && ultimo.Estado != EstadoActualizacion.AlDia)
        {
            ActualizacionCliente.OfrecerActualizar(FindForm(), MensajeActualizar(ultimo));
            return;
        }
        _ = BuscarAsync(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            sondeo.Dispose();
            parpadeo.Dispose();
            Region?.Dispose();
            ayuda.Dispose();
        }
        base.Dispose(disposing);
    }

    // Arriba a la derecha, a la izquierda de los botones de minimizar/maximizar/cerrar.
    private void Reubicar()
    {
        if (Parent == null)
        {
            return;
        }
        Left = Math.Max(0, Parent.ClientSize.Width - Width - MargenDerecho);
        Top = MargenSuperior;
    }

    private async Task BuscarAsync(bool manual)
    {
        if (consultando)
        {
            return;
        }
        consultando = true;
        if (manual)
        {
            Text = "Buscando...";
        }
        ResultadoConsultaActualizacion resultado;
        try
        {
            resultado = await ActualizacionCliente.ConsultarAsync();
        }
        finally
        {
            consultando = false;
        }
        if (!IsDisposed)
        {
            Aplicar(resultado);
        }
    }

    private void Aplicar(ResultadoConsultaActualizacion resultado)
    {
        ultimo = resultado;
        int buildNueva = resultado.Manifiesto != null ? resultado.Manifiesto.Build : 0;
        var presentacion = PresentacionBotonActualizacion.Para(resultado.Estado, buildNueva);
        Text = presentacion.Texto;
        ayuda.SetToolTip(this, TextoAyuda(resultado));
        urgencia = presentacion.Urgencia;
        if (urgencia == UrgenciaBotonActualizacion.Ninguna)
        {
            parpadeo.Stop();
            faseAlerta = false;
        }
        else
        {
            parpadeo.Start();
        }
        Reubicar();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var area = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var forma = FormaRedondeada(area, RadioEsquinas))
        using (var relleno = new SolidBrush(ColorFondo()))
        using (var borde = new Pen(ColorBorde()))
        {
            g.FillPath(relleno, forma);
            g.DrawPath(borde, forma);
        }
        var colorTexto = ColorTexto();
        int izquierda = Padding.Left;
        if (urgencia != UrgenciaBotonActualizacion.Ninguna)
        {
            // Punto de aviso fijo a la izquierda del texto.
            int d = 8;
            using (var punto = new SolidBrush(colorTexto))
            {
                g.FillEllipse(punto, Padding.Left - 4, (Height - d) / 2, d, d);
            }
            izquierda += d;
        }
        var zonaTexto = new Rectangle(izquierda, 0, Math.Max(0, Width - izquierda - Padding.Right), Height);
        TextRenderer.DrawText(g, Text, Font, zonaTexto, colorTexto,
            TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    // Naranja para una actualizacion pendiente y rojo si es obligatoria: ninguno se parece al azul de la barra.
    // Con aviso, alterna entre dos tonos cercanos (suave, sin pasar de un color a otro opuesto).
    private Color ColorFondo()
    {
        switch (urgencia)
        {
            case UrgenciaBotonActualizacion.Obligatoria:
                return faseAlerta ? Color.FromArgb(183, 28, 28) : Color.FromArgb(229, 57, 53);
            case UrgenciaBotonActualizacion.Aviso:
                return faseAlerta ? Color.FromArgb(239, 108, 0) : Color.FromArgb(255, 167, 38);
            default:
                return encima ? Color.FromArgb(222, 228, 240) : Color.FromArgb(236, 240, 248);
        }
    }

    private Color ColorBorde()
    {
        switch (urgencia)
        {
            case UrgenciaBotonActualizacion.Obligatoria:
                return Color.FromArgb(127, 0, 0);
            case UrgenciaBotonActualizacion.Aviso:
                return Color.FromArgb(191, 80, 0);
            default:
                return Color.FromArgb(190, 198, 214);
        }
    }

    private Color ColorTexto()
    {
        switch (urgencia)
        {
            case UrgenciaBotonActualizacion.Obligatoria:
                return Color.White;
            case UrgenciaBotonActualizacion.Aviso:
                return Color.FromArgb(33, 33, 33);
            default:
                return Color.FromArgb(55, 65, 85);
        }
    }

    private static GraphicsPath FormaRedondeada(Rectangle area, int radio)
    {
        int d = Math.Min(radio * 2, Math.Min(area.Width, area.Height));
        var camino = new GraphicsPath();
        camino.AddArc(area.X, area.Y, d, d, 180, 90);
        camino.AddArc(area.Right - d, area.Y, d, d, 270, 90);
        camino.AddArc(area.Right - d, area.Bottom - d, d, d, 0, 90);
        camino.AddArc(area.X, area.Bottom - d, d, d, 90, 90);
        camino.CloseFigure();
        return camino;
    }

    private static string TextoAyuda(ResultadoConsultaActualizacion resultado)
    {
        string hora = DateTime.Now.ToString("HH:mm");
        if (resultado.Estado != EstadoActualizacion.AlDia)
        {
            return "Hay una versión nueva. Haga clic para actualizar. (Última búsqueda: " + hora + ")";
        }
        return resultado.ServidorRespondio
            ? "SIGEFA está actualizado. (Última búsqueda: " + hora + ")"
            : "No se pudo consultar el servidor de versiones. (Última búsqueda: " + hora + ")";
    }

    private static string MensajeActualizar(ResultadoConsultaActualizacion resultado)
    {
        return "Hay una nueva versión de SIGEFA (build " + resultado.Manifiesto.Build + ").\n\n"
            + "Para actualizar, SIGEFA se cerrará, se instalará la nueva versión y se volverá a abrir.\n"
            + "Guarde su trabajo antes de continuar.\n\n"
            + "¿Actualizar ahora?";
    }
}
