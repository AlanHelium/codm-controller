using System.Drawing.Drawing2D;
using System.Diagnostics;

namespace Burrito.Installer;

internal static class Appearance
{
    internal static readonly Color Background=Color.FromArgb(23,25,28),Surface=Color.FromArgb(36,39,43),
        Border=Color.FromArgb(59,63,68),Text=Color.FromArgb(244,243,241),Muted=Color.FromArgb(185,190,197),
        Accent=Color.FromArgb(242,135,70),Warning=Color.FromArgb(255,183,113),Good=Color.FromArgb(99,219,171);
    internal static Font Ui(float size=10,bool bold=false)=>new("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular);
    internal static Label Label(float size=10,bool bold=false)=>new(){Font=Ui(size,bold),ForeColor=bold?Text:Muted,UseMnemonic=false};
    internal static LinkLabel Link(string caption)=>new(){Text=caption,Font=Ui(9.5f),LinkColor=Muted,LinkBehavior=LinkBehavior.HoverUnderline,
        ActiveLinkColor=Accent,VisitedLinkColor=Muted,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false};
}

internal sealed class WarmButton:Button
{
    readonly bool primary;
    bool over,down;
    internal WarmButton(string title,bool primary=false)
    {
        this.primary=primary;Text=title;Font=Appearance.Ui(10,true);Cursor=Cursors.Hand;
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);over=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);over=down=false;Invalidate();}
    protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);down=e.Button==MouseButtons.Left;Invalidate();}
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);down=false;Invalidate();}
    protected override void OnPaint(PaintEventArgs e)
    {
        if(Width<5||Height<5)return;
        var g=e.Graphics;g.Clear(Parent?.BackColor??Appearance.Background);g.SmoothingMode=SmoothingMode.AntiAlias;
        int d=Math.Clamp(DeviceDpi/6,4,Math.Min(Width,Height)-1);
        using var path=new GraphicsPath();
        path.AddArc(1,1,d,d,180,90);path.AddArc(Width-2-d,1,d,d,270,90);
        path.AddArc(Width-2-d,Height-2-d,d,d,0,90);path.AddArc(1,Height-2-d,d,d,90,90);path.CloseFigure();
        var normal=primary?Appearance.Accent:Appearance.Surface;
        using var fill=new SolidBrush(!Enabled?Appearance.Surface:down?ControlPaint.Dark(normal,.1f):over?ControlPaint.Light(normal,.13f):normal);
        using var stroke=new Pen(Focused&&ShowFocusCues?Appearance.Text:primary&&Enabled?fill.Color:Appearance.Border);
        g.FillPath(fill,path);g.DrawPath(stroke,path);
        TextRenderer.DrawText(g,Text,Font,ClientRectangle,!Enabled?Appearance.Muted:primary?Appearance.Background:Appearance.Text,
            TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|TextFormatFlags.HorizontalCenter|TextFormatFlags.SingleLine);
    }
}

internal sealed class BrandMark:Control
{
    public BrandMark(){DoubleBuffered=true;SetStyle(ControlStyles.ResizeRedraw,true);}
    protected override void OnPaint(PaintEventArgs e)
    {
        if(Width<1||Height<1)return;
        using var brush=new SolidBrush(Appearance.Accent);
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.ScaleTransform(Width/26f,Height/26f);
        g.FillPolygon(brush,new Point[]{new(0,0),new(20,0),new(26,6),new(19,13),new(26,20),new(20,26),new(0,26),new(7,19),new(18,19),new(14,15),new(10,15),new(5,10),new(16,10),new(19,7),new(7,7)});
    }
}

// Activity only; no invented percentages for OS-managed work.
internal sealed class ActivityStrip:Control
{
    readonly System.Windows.Forms.Timer timer=new(){Interval=32};
    internal ActivityStrip()
    {
        DoubleBuffered=true;SetStyle(ControlStyles.ResizeRedraw,true);
        timer.Tick+=(_,_)=>Invalidate();
        VisibleChanged+=(_,_)=>timer.Enabled=Visible&&SystemInformation.IsMenuAnimationEnabled;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Appearance.Border);
        int length=Math.Max(1,Width/4);
        var phase=timer.Enabled?(Math.Sin(Environment.TickCount64*Math.PI/900)+1)/2:0.5;
        using var fill=new SolidBrush(Appearance.Accent);
        e.Graphics.FillRectangle(fill,(int)Math.Round(phase*(Width-length)),0,length,Height);
    }
    protected override void Dispose(bool disposing){if(disposing)timer.Dispose();base.Dispose(disposing);}
}

public sealed class WizardForm:Form
{
    readonly bool _install,_preview,_componentOnly,_repairMode;
    readonly Func<string,bool,bool,Task<Outcome>> _run;
    readonly Func<bool> _restart;
    readonly string _readme;
    readonly Panel _viewport=new(){AutoScroll=true,TabIndex=0};
    readonly Panel _body=new(),_line=new(){BackColor=Appearance.Border};
    readonly Label _status=Appearance.Label(19,true),_advice=Appearance.Label(10.5f),_brand=Appearance.Label(10,true),_version=Appearance.Label(9.5f);
    readonly BrandMark _mark=new();
    readonly TextBox _path=new(){BackColor=Appearance.Surface,ForeColor=Appearance.Text,AccessibleName="安装位置",BorderStyle=BorderStyle.FixedSingle};
    readonly CheckBox _drivers=new(){Text="同时移除原有共享驱动（可能影响其他手柄软件）",AutoSize=false};
    readonly CheckBox _data=new(){Text="同时删除我的个人设置和音频（无法恢复）",AutoSize=false};
    readonly TextBox _log=new(){Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BackColor=Appearance.Surface,
        ForeColor=Appearance.Text,BorderStyle=BorderStyle.None,AccessibleName="详细记录"};
    readonly TextBox _runtimeLink=new(){ReadOnly=true,Visible=false,AccessibleName="微软运行库下载地址",
        Text="https://aka.ms/vs/17/release/vc_redist.x64.exe",BackColor=Appearance.Surface,ForeColor=Appearance.Accent,BorderStyle=BorderStyle.None};
    readonly WarmButton _repairAction=new("打开修复工具"){Visible=false},_primary=new("",true),_close=new("取消"),_choose=new("更改位置");
    readonly LinkLabel _options=Appearance.Link("安装选项"),_details=Appearance.Link("详细记录"),_guide=Appearance.Link("使用说明"),
        _save=Appearance.Link("保存记录"),_reboot=Appearance.Link("重启电脑…");
    readonly ActivityStrip _progress=new(){Visible=false};
    readonly Label _info=Appearance.Label(9);
    bool _busy,_checking,_expanded,_logs,_layingOut,_shown,_done,_update,_newer,_hostReady;
    Outcome? _outcome;
    public bool CleanupCachesOnClose {get;private set;}
    public string InstallRoot=>_path.Text;
    public WizardForm(bool install,string root,string readme,Func<string,bool,bool,Task<Outcome>> run,Func<bool> restart,
        bool preview=false,bool componentOnly=false,bool repairMode=false)
    {
        _install=install;_run=run;_restart=restart;_readme=readme;_preview=preview;_componentOnly=componentOnly;_repairMode=repairMode;
        _path.Text=root;Text=Product.Name+(_repairMode?" · 修复工具":install?" · 安装":" · 卸载");
        AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);Font=Appearance.Ui();
        BackColor=Appearance.Background;ForeColor=Appearance.Text;DoubleBuffered=true;
        FormBorderStyle=FormBorderStyle.FixedSingle;StartPosition=FormStartPosition.CenterScreen;MaximizeBox=false;
        ClientSize=new(578,310);_brand.Text="BURRITO";_version.Text="v"+Product.Version;_version.TextAlign=ContentAlignment.MiddleRight;
        _brand.TextAlign=ContentAlignment.MiddleLeft;_log.Font=Appearance.Ui(9);
        SuspendLayout();_body.SuspendLayout();
        Controls.AddRange([_viewport,_line,_primary,_close,_repairAction]);
        _viewport.Controls.Add(_body);
        _body.Controls.AddRange([_mark,_brand,_version,_status,_advice,_runtimeLink,_progress,
            _options,_path,_choose,_data,_drivers,_details,_log,_save,_guide,_reboot,_info]);
        _path.ReadOnly=_componentOnly;
        _data.CheckedChanged+=(_,_)=>RefreshOptions();
        _drivers.CheckedChanged+=(_,_)=>RefreshOptions();
        _options.Click+=(_,_)=>{_expanded=!_expanded;Reflow();};
        _details.Click+=(_,_)=>{_logs=!_logs;Reflow();if(_logs)_viewport.ScrollControlIntoView(_log);};
        _primary.Click+=async(_,_)=>await Execute();
        _close.Click+=(_,_)=>Close();
        _runtimeLink.Click+=(_,_)=>_runtimeLink.SelectAll();
        _repairAction.Click+=(_,_)=>OpenFile(LocalRecovery.RepairExe);
        _choose.Click+=(_,_)=>{
            using var picker=new FolderBrowserDialog{SelectedPath=_path.Text,Description="选择安装目录的上级文件夹",UseDescriptionForTitle=true};
            if(picker.ShowDialog(this)==DialogResult.OK)_path.Text=Path.Combine(picker.SelectedPath,"CODM手柄转换器");
        };
        _path.TextChanged+=(_,_)=>{if(!_busy)Prepare();};
        _save.Click+=(_,_)=>SaveLog();
        _guide.Click+=(_,_)=>{
            using var f=new Form{Text="使用说明",Size=new Size(700,560),StartPosition=FormStartPosition.CenterParent};
            f.Controls.Add(new RichTextBox{Dock=DockStyle.Fill,ReadOnly=true,Text=_readme,BackColor=Appearance.Surface,ForeColor=Appearance.Text});
            f.ShowDialog(this);
        };
        _reboot.Click+=(_,_)=>{
            if(!_preview&&!_busy&&_outcome?.RestartRequired==true&&MessageBox.Show(this,"请先保存其他工作。现在重启 Windows 吗？","重启电脑",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes&&!_restart())
                MessageBox.Show(this,"请从 Windows 开始菜单手动重启。",Text);
        };
        FormClosing+=(_,e)=>{if(_busy&&e.CloseReason!=CloseReason.WindowsShutDown)e.Cancel=true;};
        CancelButton=_close;
        _body.ResumeLayout(false);ResumeLayout(false);
        Prepare();
    }
    protected override void OnLoad(EventArgs e){base.OnLoad(e);_hostReady=true;Reflow();if(StartPosition==FormStartPosition.CenterScreen)CenterToScreen();}
    protected override void OnShown(EventArgs e){_shown=true;base.OnShown(e);Reflow();}
    protected override void OnDpiChanged(DpiChangedEventArgs e){base.OnDpiChanged(e);Reflow();}
    bool _otherEdition;
    public void ProtectSharedSettings()
    {
        _otherEdition=true;_data.Checked=_drivers.Checked=_expanded=false;Prepare();
    }
    void RefreshOptions(){if(!_busy&&!_install&&!_done)Prepare();}
    void Prepare()
    {
        _done=false;_outcome=null;_update=_newer=false;_runtimeLink.Visible=_repairAction.Visible=false;
        _status.ForeColor=Appearance.Text;
        if(!_install)
        {
            _status.Text="卸载 CODM 手柄转换器";
            _advice.Text=_otherEdition?"另一版本仍在使用这些设置和驱动。只卸载当前程序，保留共享内容。":(_data.Checked?"将删除个人设置和音频，无法恢复。":"保留你的个人设置和音频。")+
                (_drivers.Checked?"将同时移除共享驱动，其他手柄软件可能无法使用。":"移除程序与专用组件，保留原有共享驱动。");
            _primary.Text=(_data.Checked||_drivers.Checked)?"确认卸载":"立即卸载";
        }
        else if(_repairMode)
        {
            _status.Text="修复 CODM 手柄转换器";_advice.Text="检查程序文件、手柄驱动和输入设置，保留个人配置。";_primary.Text="开始修复";
        }
        else if(_componentOnly)
        {
            _status.Text="准备手柄组件";_advice.Text="复用已安装的驱动，按需补齐缺少的组件。";_primary.Text="准备组件";
        }
        else
        {
            Version? prior=null;
            try
            {
                string directory=SafeFiles.ValidateRoot(_path.Text);
                string p=SafeFiles.Child(directory,Product.RecordName);
                if(File.Exists(p))Version.TryParse(InstallRecord.Load(p).Version,out prior);
                if(prior==null&&File.Exists(SafeFiles.Child(directory,Product.MainName)))_update=true;
            }
            catch(Exception){ /* The setup engine validates the target again before any change. */ }
            _update|=prior!=null;
            static Version Normalize(Version v)=>new(v.Major,v.Minor,Math.Max(0,v.Build),Math.Max(0,v.Revision));
            int delta=prior==null?-1:Normalize(prior).CompareTo(Normalize(Version.Parse(Product.Version)));
            _newer=delta>0;
            _status.Text=_newer?"已安装更高版本":delta==0?"重新安装 CODM 手柄转换器":_update?"更新 CODM 手柄转换器":"安装 CODM 手柄转换器";
            _advice.Text=_newer?"请使用同版或更高版本的安装包。":_update?
                (prior==null?"保留你的键位、手感和个人配置。":delta==0?"保留当前配置，重新核对程序和手柄组件。":$"从 v{prior} 更新至 v{Product.Version}，保留你的键位和手感。"):
                "自动准备手柄驱动，缺少运行库时从微软下载。安装后可随时修复或卸载。";
            _primary.Text=_newer?"关闭":delta==0?"重新安装":_update?"立即更新":"立即安装";
        }
        _primary.Enabled=!_newer;_close.Text=_newer?"关闭":"取消";
        Reflow();
    }
    int P(int d)=>Math.Max(1,(int)Math.Round(d*DeviceDpi/96d));
    int W(Control c)=>TextRenderer.MeasureText(c.Text,c.Font).Width+P(8);
    void Reflow()
    {
        if(!_hostReady||_layingOut||IsDisposed||Disposing)return;
        _layingOut=true;
        try
        {
            SuspendLayout();_body.SuspendLayout();
            var work=Screen.FromControl(this).WorkingArea;
            var border=Size-ClientSize;
            int w=Math.Min(P(568),Math.Max(P(350),work.Width-border.Width-P(10)));
            int maxH=Math.Max(P(205),work.Height-border.Height-P(10));
            int left=P(28),footer=P(83),inner=w-left*2;
            bool wrapRepair=_repairAction.Visible&&inner<P(400);
            if(wrapRepair)footer+=P(49);
            bool showOptions=!_otherEdition&&!_componentOnly&&!_repairMode&&!_done&&!_busy;
            _options.Visible=showOptions;_options.Text=(_install?"安装选项":(_data.Checked||_drivers.Checked)?"卸载选项（已更改）":"卸载选项")+(_expanded?"  ∧":"  ∨");
            _details.Text=_logs?"收起详情  ∧":"查看详情  ∨";
            _path.Visible=_choose.Visible=showOptions&&_expanded&&_install;
            _data.Visible=_drivers.Visible=showOptions&&_expanded&&!_install;
            _log.Visible=_save.Visible=_guide.Visible=_info.Visible=_logs;
            _reboot.Visible=_logs&&!_busy&&_outcome?.RestartRequired==true;
            _info.Text="位置  "+_path.Text+Environment.NewLine+
                "手柄组件  ViGEmBus、HidHide   ·   运行库  Visual C++ x64"+Environment.NewLine+
                "请核对下载来源与校验值。安装程序和主程序尚未进行代码签名。";
            _progress.Visible=_busy;
            int Arrange(int width)
            {
                int y=P(24);
                void Paragraph(Label c,int gap)
                {
                    int h=TextRenderer.MeasureText(c.Text,c.Font,new Size(width,int.MaxValue),
                        TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix|TextFormatFlags.TextBoxControl).Height+P(4);
                    c.SetBounds(left,y,width,h);y+=h+P(gap);
                }
                _mark.SetBounds(left,y,P(22),P(22));_brand.SetBounds(left+P(30),y-P(2),P(130),P(26));
                _version.SetBounds(left+width-P(110),y-P(2),P(110),P(26));y+=P(45);
                Paragraph(_status,5);Paragraph(_advice,14);
                if(_runtimeLink.Visible){_runtimeLink.SetBounds(left,y,width,_runtimeLink.PreferredHeight);y+=_runtimeLink.Height+P(10);}
                if(_busy){_progress.SetBounds(left,y,width,P(5));y+=P(14);}
                int x=left;
                if(showOptions){_options.SetBounds(left,y,W(_options),P(29));x+=_options.Width+P(16);}
                _details.SetBounds(x,y,W(_details),P(29));y+=P(38);
                if(showOptions&&_expanded)
                {
                    if(_install)
                    {
                        int choose=Math.Max(P(106),W(_choose)+P(16));_path.SetBounds(left,y+P(6),width-choose-P(10),_path.PreferredHeight);
                        _choose.SetBounds(left+width-choose,y,choose,P(38));y+=P(51);
                    }
                    else foreach(var cb in new[]{_data,_drivers})
                    {
                        int h=Math.Max(P(31),TextRenderer.MeasureText(cb.Text,cb.Font,new Size(width-P(26),int.MaxValue),TextFormatFlags.WordBreak).Height+P(10));
                        cb.SetBounds(left,y,width,h);y+=h;
                    }
                }
                if(_logs)
                {
                    Paragraph(_info,9);
                    if(_log.TextLength!=0){_log.Visible=true;_log.SetBounds(left,y,width,P(135));y+=P(142);}else _log.Visible=false;
                    x=left;
                    foreach(var c in new[]{_guide,_save,_reboot}){c.SetBounds(x,y,W(c),P(28));x+=c.Width+P(16);}
                    _save.Visible=_log.TextLength!=0;
                    y+=P(32);
                }
                return y+P(12);
            }
            int content=Arrange(inner);
            if(content+footer>maxH){inner-=SystemInformation.VerticalScrollBarWidth;content=Arrange(inner);}
            int h=Math.Min(maxH,content+footer);
            if(ClientSize.Width!=w||ClientSize.Height!=h)ClientSize=new(w,h);
            _viewport.SetBounds(0,0,w,h-footer);
            _body.Size=new Size(inner+left*2,content);
            _line.SetBounds(0,h-footer,w,1);
            int actionY=h-P(64),actionH=P(44);
            int primary=Math.Max(P(148),W(_primary)+P(24));
            _primary.SetBounds(w-left-primary,actionY,primary,actionH);
            int cancel=Math.Max(P(86),W(_close)+P(22));
            _close.SetBounds(_primary.Left-P(8)-cancel,actionY,cancel,actionH);
            _repairAction.SetBounds(left,wrapRepair?actionY-P(49):actionY,Math.Max(P(128),W(_repairAction)+P(18)),actionH);
            _primary.Visible=!_newer;
            if(_newer)_close.Left=w-left-cancel;
            if(_shown&&StartPosition!=FormStartPosition.Manual&&Bottom>work.Bottom)Top=Math.Max(work.Top,work.Bottom-Height);
            _body.ResumeLayout(true);ResumeLayout(true);
        }
        finally{_layingOut=false;}
    }
    public void UpdateProgress(Update u)
    {
        if(IsDisposed||Disposing)return;
        if(InvokeRequired){try{BeginInvoke(()=>UpdateProgress(u));}catch(InvalidOperationException){}return;}
        if(!_busy)return;
        _log.AppendText((_log.TextLength>0?Environment.NewLine:"")+u.Text);
        string title=_checking||u.Step==0?"正在检查…":u.Step==2?"正在核对结果…":_repairMode?"正在修复…":!_install?"正在卸载…":_componentOnly?"正在准备组件…":_update?"正在更新…":"正在安装…";
        if(_status.Text!=title||_logs&&!_log.Visible){_status.Text=title;Reflow();}
    }
    void BeginRun(bool checking)
    {
        _busy=true;_checking=checking;_outcome=null;_done=false;CleanupCachesOnClose=false;_expanded=false;
        _runtimeLink.Visible=_repairAction.Visible=false;_status.ForeColor=Appearance.Text;
        _status.Text=checking?"正在检查…":!_install?"正在卸载…":_repairMode?"正在修复…":_componentOnly?"正在准备组件…":_update?"正在更新…":"正在安装…";
        _advice.Text=checking?"正在核对程序文件、驱动和输入设置。":"请保持此窗口打开。完成后不会自动重启电脑。";
        _primary.Enabled=_close.Enabled=false;_primary.Text="请稍候";_close.Visible=false;_viewport.AutoScrollPosition=Point.Empty;Reflow();
    }
    public void SetRepairChecking()=>BeginRun(true);
    public void SetCleanupRunning()=>BeginRun(false);
    void OpenFile(string file)
    {
        if(_preview||_busy)return;
        try
        {
            string root=SafeFiles.ValidateRoot(_path.Text);
            string target=SafeFiles.Child(root,file);
            if(!File.Exists(target))throw new FileNotFoundException("文件不存在，请重新运行完整安装包。");
            Process.Start(new ProcessStartInfo(target){UseShellExecute=true,WorkingDirectory=root})?.Dispose();Close();
        }
        catch(Exception ex)
        {
            _status.Text="无法打开"+(file==Product.MainName?"转换器":"修复工具");_status.ForeColor=Appearance.Warning;
            if(file==Product.MainName)_primary.Text="重试打开";
            _advice.Text=ex.Message;Reflow();
        }
    }
    async Task Execute()
    {
        if(_busy||_preview||_newer)return;
        if(_done)
        {
            if(_install&&!_repairMode&&_outcome is {ReadyToLaunch:true,RestartRequired:false,CheckNeedsApp:false,Success:true})OpenFile(Product.MainName);
            else Close();
            return;
        }
        BeginRun(false);
        try{ShowResult(await _run(_path.Text,_drivers.Checked,_data.Checked));}
        catch(Exception ex){ShowResult(new Outcome{Summary="操作未完成。"+ex.Message});}
    }
    public void ShowResult(Outcome r)
    {
        if(IsDisposed||Disposing)return;
        bool checkedOnly=_checking;
        _outcome=r;_busy=_checking=_newer=false;
        bool terminal=r.CheckNeedsApp||r.RestartRequired||r.MaintenanceBlocked;
        bool complete=r.Success&&(!_install||r.ReadyToLaunch);
        _done=terminal||complete;
        bool launch=complete&&_install&&!_repairMode&&!terminal;
        bool warning=r.HasWarnings||r.RestartRequired||r.CheckNeedsApp||r.MaintenanceBlocked;
        _status.ForeColor=complete&&!warning?Appearance.Good:complete&&!terminal?Color.FromArgb(149,200,243):Appearance.Warning;
        _status.Text=r.RestartRequired?"重启后继续":r.CheckNeedsApp?"请在转换器内检查":r.MaintenanceBlocked?"请先完成上次卸载":
            complete?(!_install?"卸载完成":_repairMode?(checkedOnly?"检查完成":"修复完成"):_componentOnly?"组件已就绪":_update?"更新完成":"安装完成"):
            checkedOnly?"发现需要处理的项目":_repairMode?"修复未完成":!_install?"卸载未完成":r.FilesInstalled?"程序已安装，组件待检查":_componentOnly?"组件尚未就绪":_update?"更新未完成":"安装未完成";
        string advice=RecoveryAdvice.For(r);
        bool runtime=advice==RuntimePrerequisite.Advice;
        if(runtime)_status.Text="需要 Visual C++ x64 运行库";
        _runtimeLink.Visible=runtime;
        _advice.Text=runtime?advice:r.RestartRequired?
            (!string.IsNullOrWhiteSpace(r.Summary)?r.Summary:"保存工作后手动重启 Windows，再打开工具检查。"):
            terminal||checkedOnly?r.Summary:
            complete?(warning||!_install||_repairMode?r.Summary:"手柄组件已就绪，可以打开转换器。"):
            string.IsNullOrWhiteSpace(advice)||advice==r.Summary?r.Summary:r.Summary+Environment.NewLine+advice;
        _repairAction.Visible=!_repairMode&&_install&&!_done&&r.FilesInstalled&&File.Exists(Path.Combine(_path.Text,LocalRecovery.RepairExe));
        _log.Text=string.Join(Environment.NewLine,_log.Lines.Append(r.Summary).Concat(r.Details).Concat(r.Retained).Where(s=>s.Length>0).Distinct());
        _primary.Text=launch?"完成并打开":terminal?"关闭":_done?"完成":_repairMode?(checkedOnly?"开始修复":"重试修复"):_install?(_componentOnly?"重新准备":_update?"重试更新":"重试安装"):"重试卸载";
        _close.Text="关闭";_close.Visible=!_done||launch;_primary.Enabled=_close.Enabled=true;
        CleanupCachesOnClose=!_install&&r.Success&&!r.RestartRequired;
        _viewport.AutoScrollPosition=Point.Empty;Reflow();
    }
    void SaveLog()
    {
        using var save=new SaveFileDialog{FileName="CODM-"+(_repairMode?"修复":_install?"安装":"卸载")+"记录.txt",Filter="文本记录|*.txt"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        try{File.WriteAllText(save.FileName,_log.Text,new System.Text.UTF8Encoding(true));}
        catch(Exception ex){MessageBox.Show(this,"保存失败。"+ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
    }
    public void SetCleanupChoices(bool drivers,bool data){_drivers.Checked=drivers;_data.Checked=data;_expanded=drivers||data;Reflow();}
    public void ScalePreviewFonts(float factor)
    {
        if(!_preview||factor<1||factor>2)return;
        foreach(Control control in _body.Controls.Cast<Control>().Concat(new Control[]{_primary,_close,_repairAction}))
            control.Font=new Font(control.Font.FontFamily,control.Font.Size*factor,control.Font.Style);
        Reflow();
    }
}
