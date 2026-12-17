using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace CloudStore.UI;

/// <summary>
/// 左右两栏 + 可拖动分隔条的自绘容器。
///
/// 为什么不用系统的 <see cref="SplitContainer"/>：
/// .NET 10 的 SplitContainer 在**布局过程中**会直接调用 GDI+ 画分隔条
/// （SplitContainer.RepaintSplitterRect），而那一刻绘图上下文可能瞬时失效，
/// GDI+ 会抛 ExternalException「A generic error occurred in GDI+」。
/// 这个异常是从窗口创建流程里抛出来的，用户看到的是「双击没反应 / 启动失败」。
/// 上游在 dotnet/winforms#14562 里修的也是这个（给 RepaintSplitterRect 包一层
/// try/catch），但那要 .NET 11 才有，.NET 10 运行时上依旧会崩。
///
/// 自己画分隔线、自己处理拖动，既没有这个坑，外观也能跟整体风格统一。
/// </summary>
internal sealed class SplitHost : Control
{
    /// <summary>分隔条的拖动热区宽度。</summary>
    private const int SeparatorSize = 8;

    private readonly Pen _linePen = new(UiEx.Divider);
    private readonly Pen _activePen = new(UiEx.Accent);

    private int _splitterDistance = 320;
    private Rectangle _separator = Rectangle.Empty;
    private bool _hover;
    private bool _dragging;
    private int _dragOffset;

    public SplitHost()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);

        // 分隔条可以用键盘移动（系统 SplitContainer 也支持，别把这能力丢了）。
        TabStop = true;
        AccessibleName = "分隔条";

        // 分隔条那 8px 留白跟两栏同色，只靠一条线分界，
        // 免得中间夹一条灰带，看着像多了一个控件。
        BackColor = UiEx.Surface;
        Panel1 = new Panel { Dock = DockStyle.None, BackColor = UiEx.Surface };
        Panel2 = new Panel { Dock = DockStyle.None, BackColor = UiEx.Surface };
        Controls.Add(Panel1);
        Controls.Add(Panel2);
    }

    /// <summary>左边一栏（对象列表）。</summary>
    public Panel Panel1 { get; }

    /// <summary>右边一栏（详情）。</summary>
    public Panel Panel2 { get; }

    /// <summary>左边一栏允许的最小宽度。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Panel1MinSize { get; set; } = 240;

    /// <summary>右边一栏允许的最小宽度。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Panel2MinSize { get; set; } = 240;

    /// <summary>用户拖动分隔条之后触发。</summary>
    public event EventHandler? SplitterMoved;

    /// <summary>分隔条左边缘到容器左边缘的距离。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SplitterDistance
    {
        get => _splitterDistance;
        set
        {
            int clamped = Clamp(value);

            if (clamped == _splitterDistance)
            {
                return;
            }

            _splitterDistance = clamped;
            LayoutPanels();
            Invalidate();
        }
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        LayoutPanels();
    }

    /// <summary>按当前分隔条位置摆好两栏。</summary>
    private void LayoutPanels()
    {
        int distance = Clamp(_splitterDistance);
        _splitterDistance = distance;

        int right = Math.Max(0, Width - distance - SeparatorSize);

        Panel1.SetBounds(0, 0, distance, Height);
        Panel2.SetBounds(distance + SeparatorSize, 0, right, Height);
        _separator = new Rectangle(distance, 0, SeparatorSize, Height);
    }

    /// <summary>把分隔条位置限制在两栏最小宽度之间。</summary>
    private int Clamp(int value)
    {
        int max = Math.Max(Panel1MinSize, Width - Panel2MinSize - SeparatorSize);

        if (max < Panel1MinSize)
        {
            // 窗口还没铺开（宽度不够），先按最小值摆，等布局完再校正。
            return Panel1MinSize;
        }

        return Math.Clamp(value, Panel1MinSize, max);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        if (_separator.IsEmpty)
        {
            return;
        }

        int x = _separator.X + SeparatorSize / 2;

        // 注意：这里不能写 `using var pen = ...`。
        // _linePen / _activePen 是缓存起来复用的画笔，
        // 用 using 会在第一次绘制之后就把它们销毁掉，
        // 第二帧再画就抛「参数无效」。
        Pen pen = _hover || _dragging ? _activePen : _linePen;
        e.Graphics.DrawLine(pen, x, 0, x, Math.Max(0, Height - 1));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);

        if (e.Button != MouseButtons.Left || !_separator.Contains(e.Location))
        {
            return;
        }

        _dragging = true;
        _dragOffset = e.X - _splitterDistance;
        Capture = true;
        Focus();
        Invalidate();
    }

    /// <summary>左右方向键微调分隔条（按住 Ctrl 调得更多）。</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        int step = e.Control ? 40 : 10;

        switch (e.KeyCode)
        {
            case Keys.Left:
                SplitterDistance = _splitterDistance - step;
                e.Handled = true;
                SplitterMoved?.Invoke(this, EventArgs.Empty);
                break;

            case Keys.Right:
                SplitterDistance = _splitterDistance + step;
                e.Handled = true;
                SplitterMoved?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (_dragging)
        {
            SplitterDistance = e.X - _dragOffset;
            return;
        }

        bool over = _separator.Contains(e.Location);

        if (over == _hover)
        {
            return;
        }

        _hover = over;
        Cursor = over ? Cursors.SizeWE : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);

        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        Capture = false;
        Invalidate();
        SplitterMoved?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);

        if (_hover)
        {
            _hover = false;
            Cursor = Cursors.Default;
            Invalidate();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _linePen.Dispose();
            _activePen.Dispose();
        }

        base.Dispose(disposing);
    }
}
