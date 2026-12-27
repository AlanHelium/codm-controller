using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace CODMControllerProbe;

// Let Windows keep scroll range, wheel, thumb dragging and accessibility.
internal sealed class StudioScrollPanel : Panel
{
    [DllImport("uxtheme.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern int SetWindowTheme(IntPtr handle, string name, string? id);
    internal StudioScrollPanel() { DoubleBuffered = true; }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!SystemInformation.HighContrast && Application.RenderWithVisualStyles)
            SetWindowTheme(Handle, "DarkMode_Explorer", null);
    }
}

// Paint the closed field as a single surface. The list, keyboard navigation,
// focus management and UI Automation still belong to the native combo box.
internal sealed class StudioPicker : ComboBox
{
    private bool _hover;
    internal StudioPicker()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        BackColor = StudioTheme.Background;
        ForeColor = StudioTheme.Text;
        if (SystemInformation.HighContrast) return;
        DrawMode = DrawMode.OwnerDrawFixed;
        ItemHeight = Math.Max(Dpi.Px(25), Font.Height + Dpi.Px(6));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Invalidate(); }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count) return;
        bool active = (e.State & DrawItemState.Selected) != 0;
        using var fill = new SolidBrush(active ? StudioTheme.Selected : BackColor);
        e.Graphics.FillRectangle(fill, e.Bounds);
        var text = Rectangle.Inflate(e.Bounds, -Dpi.Px(8), 0);
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, text,
            active ? StudioTheme.Accent : ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? StudioTheme.Surface);
        if (Width < 8 || Height < 8) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = StudioTheme.SoftRect(new RectangleF(1,1,Width-2,Height-2), Dpi.Px(7));
        using var fill = new SolidBrush(BackColor);
        using var edge = new Pen(Focused ? StudioTheme.Accent : _hover ? StudioTheme.Muted : StudioTheme.Border);
        g.FillPath(fill, path);
        g.DrawPath(edge, path);
        int x = Width-Dpi.Px(16), y = Height/2, r=Dpi.Px(4);
        using var arrow = new Pen(Enabled ? ForeColor : StudioTheme.Muted, 1.5f*Dpi.Scale)
            {StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        g.DrawLines(arrow, new[]{new Point(x-r,y-r/2),new Point(x,y+r/2),new Point(x+r,y-r/2)});
        TextRenderer.DrawText(g, Text, Font, new Rectangle(Dpi.Px(10),0,Math.Max(1,Width-Dpi.Px(42)),Height),
            Enabled ? ForeColor : StudioTheme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}
