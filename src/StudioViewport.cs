using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CODMControllerProbe;

// Keep transition pixels in one ordinary opaque child. Applying a layered
// style to a live WinForms container lets its descendant HWNDs paint separately.
internal sealed class StudioViewport : Panel
{
    [DllImport("user32.dll", EntryPoint="SystemParametersInfoW")]
    private static extern bool Animations(uint action, uint value, out int enabled, uint flags);

    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 15 };
    private Transition? _film;
    private long _started;
    private int _ticket;
    internal bool IsFading => _film != null;
    internal Control? Current => Controls.Cast<Control>().FirstOrDefault(c => c != _film && c.Visible && !c.IsDisposed);

    internal StudioViewport()
    {
        DoubleBuffered = true;
        _clock.Tick += (_, _) => Step();
        SizeChanged += (_, _) => Finish();
        VisibleChanged += (_, _) => { if (!Visible) Finish(); };
    }

    // Draw only the app's own viewport. No desktop capture, no file output.
    // Limit temporary memory to two 12 MiB frames, even on very large displays.
    private bool CanAnimate(bool requested) =>
        requested && Visible && IsHandleCreated && Width > 0 && Height > 0 &&
        (long)Width * Height <= 3_145_728 && FindForm()?.WindowState != FormWindowState.Minimized &&
        !SystemInformation.HighContrast && !SystemInformation.TerminalServerSession &&
        Animations(0x1042, 0, out int enabled, 0) && enabled != 0;

    private static Bitmap? Render(Control page, Size size)
    {
        if (page.IsDisposed || !page.IsHandleCreated || !page.Visible || page.Size != size) return null;
        Bitmap? frame = null;
        try
        {
            frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
            page.DrawToBitmap(frame, new Rectangle(Point.Empty, size));
            return frame;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or ExternalException or OutOfMemoryException)
        {
            frame?.Dispose();
            return null;
        }
    }

    // Freeze the outgoing page before controls are hidden, resized or disposed.
    // On a second quick click retain the already composed frame until the new
    // page is ready, without revealing an intermediate tab or queuing effects.
    internal void BeginSwitch(bool motion)
    {
        if (!CanAnimate(motion)) { Finish(); return; }
        if (_film != null)
        {
            _ticket++;
            _clock.Stop();
            _film.Interrupted = true;
            return;
        }
        if (Current is not {} page || Render(page, ClientSize) is not {} from) return;
        var film = new Transition(from) { Bounds = ClientRectangle, BackColor = BackColor, Visible = false };
        _film = film;
        Controls.Add(film);
        film.BringToFront();
        film.Show();
        film.Update();
    }

    internal void ShowPage(Control destination)
    {
        if (destination.IsDisposed || destination.Parent != this) { Finish(); return; }
        int ticket = ++_ticket;
        Controls.SetChildIndex(destination, _film == null ? 0 : 1);
        destination.Show();
        foreach (Control c in Controls)
            if (c != destination && c != _film && c.Visible) c.Hide();
        destination.PerformLayout();
        foreach (Control child in destination.Controls)
            if (child is SettingsForm settings) settings.SettleStudioLayout();
        if (_film is not {} film) return;
        if (film.Interrupted) { Finish(); return; }
        // Include the render cost in the motion budget. An overloaded UI
        // should reveal the current page rather than play a delayed animation.
        _started = Stopwatch.GetTimestamp();
        // Let first-show callbacks and scroll extents settle behind the frozen
        // page. A navigation superseded by a new click must never be replayed.
        BeginInvoke(() =>
        {
            if (ticket != _ticket || _film != film || IsDisposed || Disposing) return;
            if (Stopwatch.GetElapsedTime(_started).TotalMilliseconds >= Duration ||
                Render(destination, ClientSize) is not {} to) { Finish(); return; }
            if (ticket != _ticket || _film != film || film.IsDisposed) { to.Dispose(); return; }
            film.SetTarget(to);
            _clock.Start();
            Step();
        });
    }

    private const int Duration = 138;
    private void Step()
    {
        if (_film is not {} film || film.IsDisposed || !Visible || FindForm()?.WindowState == FormWindowState.Minimized)
        { Finish(); return; }
        double t = Stopwatch.GetElapsedTime(_started).TotalMilliseconds / Duration;
        if (t >= 1) { Finish(); return; }
        film.Present(t);
    }

    internal void Finish()
    {
        _ticket++;
        _clock.Stop();
        if (_film is not {} film) return;
        _film = null;
        film.Dispose();
        if (!IsDisposed && !Disposing && Visible && Current is {} target)
            target.Update();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Finish(); _clock.Dispose(); }
        base.Dispose(disposing);
    }

    private sealed class Transition : Control
    {
        private readonly Bitmap _from;
        private Bitmap? _to;
        private double _progress;
        internal bool Interrupted;
        internal Transition(Bitmap from)
        {
            _from = from;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.None;
        }
        internal void SetTarget(Bitmap to) { _to = to; }
        internal void Present(double progress) { _progress = progress; Invalidate(); Update(); }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { m.Result = (IntPtr)(-1); return; } // HTTRANSPARENT
            base.WndProc(ref m);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            // A single picture per frame keeps old and new text mutually
            // exclusive. The dimming is bounded so the panel never flashes black.
            const double cut = .30;
            bool incoming = _to != null && _progress >= cut;
            var image = incoming ? _to! : _from;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            e.Graphics.DrawImageUnscaled(image, 0, 0);
            double phase = incoming ? (_progress-cut)/(1-cut) : 1-_progress/cut;
            phase = Math.Clamp(phase, 0, 1);
            int shade = (int)Math.Round(144 * (1-phase*phase*(3-2*phase)));
            if (shade > 0)
            {
                using var tint = new SolidBrush(Color.FromArgb(shade, BackColor));
                e.Graphics.FillRectangle(tint, ClientRectangle);
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { _from.Dispose(); _to?.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
