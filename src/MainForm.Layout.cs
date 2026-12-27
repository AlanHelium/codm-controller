using System.Runtime.InteropServices;
namespace CODMControllerProbe;

public partial class MainForm
{
    private TableLayoutPanel? _studioShell;
    private StudioViewport _studioContent=null!;
    private readonly List<StudioNav> _studioNav=new();
    private readonly List<Form> _studioForms=new();
    private Control? _studioHome;
    private Label? _studioDevice,_studioTier,_studioAds,_studioMove,_studioProfile;
    private int _studioSection;
    private bool _studioNavigating,_studioLang,_studioSync;
    private StudioSlider? _studioSensitivity,_studioAdsSlider;
    private StudioNumber? _studioSensitivityNumber,_studioAdsNumber;
    private StudioCurve? _studioGraph;
    private StudioControllerHero? _studioHero;
    private Label? _studioState;
    private readonly ControllerDiscovery _controllerDiscovery=new();
    private readonly System.Windows.Forms.Timer _studioRefresh=new(){Interval=500};
    private readonly System.Windows.Forms.Timer _deviceRefresh=new(){Interval=100};
    private long _nextDiscovery;

    private int _studioStick=1;
    private (int Level,int Ads,string Key)? _shownTuning;
    private readonly List<(Button Button,string Key)> _studioCurveButtons=new();
    private static string[] StudioSections=>new[]{Lang.T("总览","Overview"),Lang.T("手感调校","Feel tuning"),Lang.T("键位映射","Key mapping"),Lang.T("移动与奔跑","Move & sprint"),Lang.T("光标与交互","Cursor & holds"),Lang.T("震动与音频提示","Rumble & audio"),Lang.T("工具与配置","Tools & config"),Lang.T("实验性功能","Experimental")};
    private void BuildHomeShell()
    {
        Controls.Clear();BackgroundImage=null;BackColor=StudioTheme.Background;FormBorderStyle=FormBorderStyle.None;
        Padding=new Padding(Dpi.Px(1));AutoScaleMode=AutoScaleMode.Dpi;DoubleBuffered=true;
        ClientSize=new Size(Math.Min(Dpi.Px(1120),Screen.FromControl(this).WorkingArea.Width-Dpi.Px(30)),Math.Min(Dpi.Px(800),Screen.FromControl(this).WorkingArea.Height-Dpi.Px(40)));
        MinimumSize=new Size(Dpi.Px(900),Dpi.Px(640));_studioLang=Lang.En;
        _studioShell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=2,Margin=Padding.Empty};
        _studioShell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,Dpi.Px(208)));_studioShell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        _studioShell.RowStyles.Add(new RowStyle(SizeType.Absolute,Dpi.Px(56)));_studioShell.RowStyles.Add(new RowStyle(SizeType.Percent,100));Controls.Add(_studioShell);
        var caption=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,BackColor=StudioTheme.Sidebar,Margin=Padding.Empty,Padding=new Padding(Dpi.Px(20),Dpi.Px(8),Dpi.Px(10),Dpi.Px(8))};
        caption.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,Dpi.Px(40)));caption.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));caption.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        caption.Controls.Add(new StudioBrand{Dock=DockStyle.Fill,Margin=new Padding(0,Dpi.Px(4),Dpi.Px(8),Dpi.Px(4))},0,0);
        _lblTitle.Dock=DockStyle.Fill;_lblTitle.Font=StudioTheme.Font(11,FontStyle.Bold);_lblTitle.ForeColor=StudioTheme.Text;_lblTitle.Margin=Padding.Empty;_lblTitle.TextAlign=ContentAlignment.MiddleLeft;caption.Controls.Add(_lblTitle,1,0);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=false,Margin=Padding.Empty,Padding=new Padding(0,Dpi.Px(2),0,0)};
        foreach(var button in new[]{btnLang,btnVersion}){button.AutoSize=false;button.MinimumSize=Size.Empty;button.Size=new Size(Dpi.Px(80),Dpi.Px(36));button.Margin=new Padding(Dpi.Px(6),0,0,0);button.Padding=Padding.Empty;button.Font=StudioTheme.Font(9,FontStyle.Bold);Assets.StyleOutline(button);actions.Controls.Add(button);}btnVersion.Click+=(_,_)=>OpenUnlock();
        foreach(var item in new[]{(StudioCaptionAction.Minimize,(Action)(()=>WindowState=FormWindowState.Minimized)),(StudioCaptionAction.Maximize,()=>WindowState=WindowState==FormWindowState.Maximized?FormWindowState.Normal:FormWindowState.Maximized),(StudioCaptionAction.Close,()=>Close())}) {
            var b=new StudioCaptionButton(item.Item1){Margin=new Padding(Dpi.Px(6),0,0,0),Padding=Padding.Empty};b.Click+=(_,_)=>item.Item2();SizeChanged+=(_,_)=>b.Invalidate();actions.Controls.Add(b);
        }
        caption.Controls.Add(actions,2,0);_studioShell.Controls.Add(caption,0,0);_studioShell.SetColumnSpan(caption,2);
        void Drag(object? _,MouseEventArgs e){if(e.Button!=MouseButtons.Left)return;ReleaseCapture();StudioSendMessage(Handle,0xA1,2,0);}
        caption.MouseDown+=Drag;_lblTitle.MouseDown+=Drag;caption.DoubleClick+=(_,_)=>WindowState=WindowState==FormWindowState.Maximized?FormWindowState.Normal:FormWindowState.Maximized;
        var sidebar=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=Padding.Empty,BackColor=StudioTheme.Sidebar,Padding=new Padding(0,Dpi.Px(24),0,Dpi.Px(20))};
        sidebar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));sidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));sidebar.RowStyles.Add(new RowStyle(SizeType.Percent,100));sidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var nav=UiLayout.Stack();nav.BackColor=StudioTheme.Sidebar;
        for(int i=0;i<StudioSections.Length;i++){int section=i;var b=new StudioNav{Text=StudioSections[i],Symbol=i,Font=StudioTheme.Font(10),Height=Dpi.Px(48),Margin=new Padding(0,0,0,Dpi.Px(4)),AccessibleName=StudioSections[i]};b.Click+=(_,_)=>{if(section!=_studioSection||_studioForms.Any(f=>f is not SettingsForm))ShowStudioSection(section);};_studioNav.Add(b);UiLayout.Add(nav,b);}
        sidebar.Controls.Add(nav,0,0);var signature=UiLayout.Stack(12);signature.BackColor=StudioTheme.Sidebar;_editionSignature=StudioText("",8,true,StudioTheme.Muted);_editionTag=StudioText("",8,false,StudioTheme.Muted);UiLayout.Add(signature,_editionSignature);UiLayout.Add(signature,_editionTag);sidebar.Controls.Add(signature,0,2);_studioShell.Controls.Add(sidebar,0,1);
        _studioContent=new StudioViewport{Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=StudioTheme.Background};_studioShell.Controls.Add(_studioContent,1,1);
        InstallStandardPresentation();
        lblStatus.TextChanged+=(_,_)=>RefreshStudioState();_lblSummary.TextChanged+=(_,_)=>RefreshStudioState();ShowStudioSection(0);UiLayout.FitText(_studioShell);FormClosing+=(_,_)=>{_studioContent.Finish();CloseStudioForms();};SizeChanged+=(_,_)=>{if(WindowState==FormWindowState.Minimized)_studioContent.Finish();};
        _studioRefresh.Tick+=(_,_)=>{
            if(Environment.TickCount64>=_nextDiscovery){_nextDiscovery=Environment.TickCount64+1200;_controllerDiscovery.Refresh();}
            if(!_running){_gameKeys.Pump();_wasdShiftHold.Pump();}CheckNewPhysicalDevices();RefreshStudioState();
        };
        Shown+=(_,_)=>{if(!UiPreview.Enabled){_controllerDiscovery.Refresh();_studioRefresh.Start();}};
        _deviceRefresh.Tick+=(_,_)=>{_deviceRefresh.Stop();_nextDiscovery=Environment.TickCount64+1200;_controllerDiscovery.Refresh();};
        FormClosed+=(_,_)=>{_studioRefresh.Stop();_studioRefresh.Dispose();_deviceRefresh.Stop();_deviceRefresh.Dispose();_controllerDiscovery.Dispose();};
        Paint+=(_,e)=>{using var border=new Pen(StudioTheme.Border);e.Graphics.DrawRectangle(border,0,0,Width-1,Height-1);};
    }
    private static Label StudioText(string text,float size=10,bool bold=false,Color? color=null)=>new(){Text=text,AutoSize=true,Font=StudioTheme.Font(size,bold?FontStyle.Bold:FontStyle.Regular),ForeColor=color??StudioTheme.Text,BackColor=Color.Transparent,Margin=new Padding(0,0,0,Dpi.Px(8))};
    private static Button StudioAction(string text,Action action,bool primary=false){var b=new StudioButton{Text=text,AutoSize=true,MinimumSize=new Size(Dpi.Px(100),Dpi.Px(40)),Padding=new Padding(Dpi.Px(12),Dpi.Px(6),Dpi.Px(12),Dpi.Px(6)),Font=StudioTheme.Font(10,FontStyle.Bold),Margin=new Padding(0,0,Dpi.Px(10),Dpi.Px(8))};if(primary)Assets.StylePrimary(b);else Assets.StyleOutline(b);b.Click+=(_,_)=>action();return b;}
    private static Panel Divider()=>new(){Height=Dpi.Px(1),BackColor=StudioTheme.Border,Margin=new Padding(0,Dpi.Px(14),0,Dpi.Px(18))};
    private void CloseStudioForms(){bool was=_studioNavigating;_studioNavigating=true;foreach(var f in _studioForms.ToArray().Reverse())if(!f.IsDisposed){f.Close();f.Dispose();}_studioForms.Clear();_studioNavigating=was;}
    private Panel? _homePage,_tuningPage;
    private Action<int>? _selectTuningStick;
    private bool _cachedEnglish;
    private int _cachedDpi;
    private sealed record RootView(SettingsForm Form,Control Container,long Revision,bool Sony);
    private readonly Dictionary<int,RootView> _roots=new();
    private long _settingsRevision;
    private bool _pageMotion=true;
    private int _navigationId;
    private bool _invalidateStudioPages;

    // The button that requested a refresh may still be in its click handler.
    // A later navigation (including opening an editor) owns the viewport.
    private void QueueStudioRefresh()
    {
        if(!IsHandleCreated||IsDisposed||Disposing)return;
        int id=_navigationId;
        BeginInvoke(()=>{
            if(id==_navigationId&&!IsDisposed&&!Disposing)ShowStudioSection(_studioSection);
        });
    }
    private void ClearRootViews()
    {
        _studioContent.Finish();
        foreach(var view in _roots.Values)_studioForms.Remove(view.Form);
        CloseStudioForms();
        foreach(var c in new Control[]{lblStatus,lblHidHide,btnToggle})c.Parent?.Controls.Remove(c);
        foreach(var panel in _studioContent.Controls.Cast<Control>().ToArray())panel.Dispose();
        _roots.Clear();
        _invalidateStudioPages=false;
        _controllerSource=null;_studioHome=null;_studioHero=null;_studioState=null;_shownTuning=null;_studioSensitivity=null;_studioAdsSlider=null;_studioGraph=null;_studioCurveButtons.Clear();
        _homePage=_tuningPage=null;_selectTuningStick=null;_cachedEnglish=Lang.En;_cachedDpi=DeviceDpi;
    }
    internal void ShowStudioSection(int section)
    {
        if(_studioShell==null||IsDisposed||Disposing||_studioNavigating)return;
        int next=Math.Clamp(section,0,7);
        
        bool rebuild=_invalidateStudioPages||_cachedEnglish!=Lang.En||DeviceDpi!=_cachedDpi;
        if (rebuild) _studioContent.Finish();
        else if (!_studioContent.IsFading || _studioContent.Current != null)
            _studioContent.BeginSwitch(_pageMotion && (next!=_studioSection || _studioForms.Any(f=>f is not SettingsForm)));
        _navigationId++;
        _studioNavigating=true;
        _studioContent.SuspendLayout();
        Control? target=null;
        try{
            // Returning from a child alone should preserve the other seven pages.
            if(rebuild)ClearRootViews();
            else{
                if(_roots.TryGetValue(_studioSection,out var root))_studioForms.Remove(root.Form);
                var dialogs=_studioForms.Select(form=>form.Parent).ToArray();
                CloseStudioForms();
                foreach(var popup in dialogs)popup?.Dispose();
            }
            _studioSection=next;
            for(int i=0;i<_studioNav.Count;i++){
                bool selected=i==next;if(_studioNav[i].Selected==selected)continue;
                _studioNav[i].Selected=selected;_studioNav[i].Invalidate();
            }
            if(next==0){
                if(_homePage==null)BuildStudioOverview();
                target=_homePage;
            }else if(next==1){
                if(_tuningPage==null)BuildStudioFeel();
                else _selectTuningStick?.Invoke(_studioStick);
                target=_tuningPage;
            }else{
                if(_roots.TryGetValue(next,out var cached)&&(cached.Revision!=_settingsRevision||cached.Sony!=_sourceIsDs||cached.Container.IsDisposed||cached.Form.IsDisposed)){
                    _roots.Remove(next);cached.Container.Dispose();
                }
                if(!_roots.TryGetValue(next,out cached)){
                    OpenSettings(next-1);
                    var form=(SettingsForm)_studioForms[^1];
                    cached=new RootView(form,form.Parent!,_settingsRevision,_sourceIsDs);
                    _roots[next]=cached;
                }else _studioForms.Add(cached.Form);
                target=cached.Container;
            }
        }catch{
            _studioContent.Finish();throw;
        }finally{_studioContent.ResumeLayout(true);_studioNavigating=false;}
        RefreshStudioState();
        if(target!=null){
            _studioContent.ShowPage(target);
            if(target==_tuningPage)_studioGraph?.Invalidate();
        }
    }


    private UiStack StudioPage(string title,string eyebrow,string hint="")
    {
        var page=new StudioScrollPanel{Dock=DockStyle.Fill,AutoScroll=true,BackColor=StudioTheme.Background,Padding=new Padding(Dpi.Px(32),Dpi.Px(26),Dpi.Px(32),Dpi.Px(22))};_tuningPage=page;_studioContent.Controls.Add(page);page.SendToBack();var body=UiLayout.Stack();page.Controls.Add(body);UiLayout.Add(body,StudioText(eyebrow,8,false,StudioTheme.Muted));var heading=StudioText(title,26,true);heading.Margin=new Padding(0,Dpi.Px(4),0,Dpi.Px(8));UiLayout.Add(body,heading);
        if(hint.Length>0){var note=StudioText(hint,10,false,StudioTheme.Muted);note.Margin=new Padding(0,0,0,Dpi.Px(22));UiLayout.Add(body,note);}page.SizeChanged+=(_,_)=>UiLayout.FitText(body);return body;
    }
    private void BuildStudioFeel()
    {
        var body=StudioPage(Lang.T("找到你的手感","Find your feel"),Lang.T("设置 / 手感调校","SETTINGS / FEEL"),Lang.T("查看腰射与开镜响应，调整即时生效并自动保存。","Review hip and ADS response. Changes apply and save automatically."));
        var tabs=new TableLayoutPanel{AutoSizeMode=AutoSizeMode.GrowAndShrink,AutoSize=false,Height=Dpi.Px(48),Dock=DockStyle.Top,ColumnCount=2,RowCount=1,Margin=new Padding(0,0,0,Dpi.Px(18))};tabs.RowStyles.Add(new RowStyle(SizeType.AutoSize));tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));Button? hip=null,ads=null;
        void Select(int index){_studioStick=index;if(hip!=null)Assets.StyleCapsule(hip,index==1,false);if(ads!=null)Assets.StyleCapsule(ads,index==2,false);_studioGraph?.Invalidate();}
        hip=StudioAction(Lang.T("腰射","Hip fire"),()=>Select(1));ads=StudioAction(Lang.T("开镜","ADS"),()=>Select(2));hip.Dock=ads.Dock=DockStyle.Fill;tabs.Controls.Add(hip,0,0);tabs.Controls.Add(ads,1,0);UiLayout.Add(body,tabs);_selectTuningStick=Select;Select(_studioStick);
        var card=UiLayout.Stack(16);card.BackColor=StudioTheme.Surface;card.IsCard=true;card.Margin=new Padding(0,0,0,Dpi.Px(16));var graphHead=new TableLayoutPanel{AutoSizeMode=AutoSizeMode.GrowAndShrink,AutoSize=false,Height=Dpi.Px(48),Dock=DockStyle.Top,ColumnCount=3,RowCount=1};graphHead.RowStyles.Add(new RowStyle(SizeType.AutoSize));graphHead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));graphHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));graphHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));graphHead.Controls.Add(StudioText(Lang.T("响应曲线","Response curve"),11,true),0,0);graphHead.Controls.Add(StudioAction(Lang.T("恢复默认","Restore defaults"),RestoreStudioFeelDefaults),1,0);graphHead.Controls.Add(StudioAction(Lang.T("编辑曲线 →","Edit curve →"),OpenFeelForm),2,0);UiLayout.Add(card,graphHead);
        var graphRow=new TableLayoutPanel{Dock=DockStyle.Top,ColumnCount=2,RowCount=1,Height=Dpi.Px(160)};graphRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));graphRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,Dpi.Px(132)));graphRow.RowStyles.Add(new RowStyle(SizeType.Percent,100));_studioGraph=new StudioCurve(()=>_studioStick==1?_curveRight:_curveRightAds){Dock=DockStyle.Fill,BackColor=StudioTheme.Surface};_studioGraph.Cursor=Cursors.Hand;_studioGraph.Click+=(_,_)=>OpenFeelForm();graphRow.Controls.Add(_studioGraph,0,0);var styles=UiLayout.Stack();styles.Margin=new Padding(Dpi.Px(12),Dpi.Px(18),0,0);
        foreach(var style in new[]{("std",Lang.T("标准","Standard")),("lin",Lang.T("线性","Linear")),("dyn",Lang.T("动态","Dynamic"))}){string key=style.Item1;var b=StudioAction(style.Item2,()=>{SwitchPack(key);RefreshStudioState();});b.MinimumSize=new Size(0,Dpi.Px(40));UiLayout.Add(styles,b);_studioCurveButtons.Add((b,key));}graphRow.Controls.Add(styles,1,0);UiLayout.Add(card,graphRow);UiLayout.Add(body,card);
        void Parameter(string title,int value,int min,int max,Action<int> changed,out StudioSlider slider,out StudioNumber number){var row=new TableLayoutPanel{AutoSizeMode=AutoSizeMode.GrowAndShrink,AutoSize=true,Dock=DockStyle.Top,ColumnCount=2,RowCount=2,Margin=new Padding(0,0,0,Dpi.Px(14))};row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,Dpi.Px(170)));row.RowStyles.Add(new RowStyle(SizeType.AutoSize));row.RowStyles.Add(new RowStyle(SizeType.AutoSize));row.Controls.Add(StudioText(title,11,true),0,0);
            var n=new StudioNumber{Minimum=min,Maximum=max,Value=Math.Clamp(value,min,max),DisplaySuffix=max==20?" / 20":"%",Dock=DockStyle.Top,Font=StudioTheme.Font(11),BackColor=StudioTheme.Background,ForeColor=StudioTheme.Text,AccessibleName=title,Margin=new Padding(Dpi.Px(14),0,0,0)};var s=new StudioSlider{Minimum=min,Maximum=max,Value=Math.Clamp(value,min,max),Dock=DockStyle.Top,Height=Dpi.Px(34),AccessibleName=title,Margin=new Padding(0,Dpi.Px(2),0,0)};row.Controls.Add(n,1,0);row.Controls.Add(s,0,1);row.SetColumnSpan(s,2);
            bool syncing=false;void Set(int v){if(syncing||_studioSync)return;syncing=true;try{s.Value=v;n.Value=v;changed(v);RefreshStudioState();}finally{syncing=false;}}s.ValueChanged+=(_,_)=>Set(s.Value);n.ValueChanged+=(_,_)=>Set((int)n.Value);UiLayout.Add(body,row);slider=s;number=n;}
        Parameter(Lang.T("灵敏度 · 1 慢 / 20 快","Sensitivity · 1 slow / 20 fast"),_freeSensLevel+1,1,20,v=>SetSensLevelFromSettings(v-1),out _studioSensitivity,out _studioSensitivityNumber);Parameter(Lang.T("开镜倍率 · %","ADS multiplier · %"),(int)Math.Round(_adsMultiplier*100),50,150,v=>SetAdsMultiplierFromSettings(v/100f),out _studioAdsSlider,out _studioAdsNumber);
        var advanced=UiLayout.Stack();advanced.Visible=false;var expand=StudioAction(Lang.T("⌄  高级调校","⌄  Advanced tuning"),()=>{advanced.Visible=!advanced.Visible;UiLayout.FitText(body);});expand.TextAlign=ContentAlignment.MiddleLeft;UiLayout.Add(body,expand);UiLayout.Add(advanced,StudioText(Lang.T("反死区、横纵灵敏度、控制点和输出频率可在曲线编辑器中调整。","Tune anti-deadzone, axis sensitivity, control points and output rate in the curve editor."),9,false,StudioTheme.Muted));UiLayout.Add(advanced,StudioAction(Lang.T("进入完整曲线编辑 →","Open full curve editor →"),OpenFeelForm));UiLayout.Add(body,advanced);UiLayout.Add(body,StudioText(Lang.T("调整会自动保存，无需关闭页面。","Changes save automatically; you can stay on this page."),8,false,StudioTheme.Muted));UiLayout.FitText(body);
    }
    private void RefreshStudioState()
    {
        if(_studioShell==null||_studioNavigating||IsDisposed||Disposing)return;
        
        if(_studioSection==0&&_studioHome!=null&&!_studioHome.IsDisposed){bool freshInput=_captureFrameAt!=0&&Environment.TickCount64-_captureFrameAt<1000;var visual=ControllerVisuals.Select(_controllerDiscovery.Devices,freshInput&&SonyHidPad.IsOpen?SonyHidPad.DevicePath:freshInput&&XboxHidPad.IsOpen?XboxHidPad.DevicePath:"",_running&&freshInput&&_sourceSlot>=0&&!SonyHidPad.IsOpen&&!XboxHidPad.IsOpen,_controllerDiscovery.XInputConnected);
            var actualVisual=visual;
            bool working=_running&&!_outputPaused&&_physicalSessionReady&&_ds4!=null&&actualVisual.Connected;
            string startupError=_componentWaiting&&_componentReadyObserved?"":_conversionError;
            _studioHero?.SetController(visual,working&&!_startingConversion&&startupError.Length==0);_studioDevice!.Text=visual.Title;
            _studioState!.Text=_startingConversion?Lang.T("● 正在准备转换，请稍候","● Preparing conversion…"):
                startupError.Length>0?"● "+startupError:
                _componentWaiting&&_componentReadyObserved?Lang.T("● 组件已就绪，可以重试启动","● Components ready; retry conversion"):
                _vigemBusMissing?Lang.T("● 转换暂不可用 · 请检查设备","● Conversion unavailable · check device"):
                !visual.Connected?Lang.T("● 等待连接手柄","● Waiting for a controller"):
                working?Lang.T("● 转换已成功启动","● Conversion started successfully"):
                _running?Lang.T("● 已连接 · 等待有效输入","● Connected · waiting for valid input"):
                Lang.T("● 已连接 · 可以开始转换","● Connected · ready to start");
            _studioState.ForeColor=startupError.Length>0?(_componentWaiting?StudioTheme.Accent:Assets.ErrRed):working?Assets.OkGreen:visual.Connected?StudioTheme.Accent:StudioTheme.Muted;_studioTier!.Text=$"{_freeSensLevel+1} / 20";_studioAds!.Text=$"{Math.Round(_adsMultiplier*100)}%";_studioMove!.Text=_expTouchMove?Lang.T("触屏","Touch"):_expWasdMove?"WASD":Lang.T("原生摇杆","Analog");string style=_activePackKey.EndsWith("dyn")?Lang.T("动态曲线","Dynamic"):_activePackKey.EndsWith("std")?Lang.T("标准曲线","Standard"):Lang.T("线性曲线","Linear");_studioProfile!.Text=(_nativeInput?Lang.T("手柄原生","Pad native"):Lang.T("键鼠","Keyboard / mouse"))+" · "+style;_controllerSource!.Text=Lang.T("实体手柄 · 标准转换链路","Physical controller · standard conversion");}
        if(_studioState is {IsDisposed:false}&&SettingsStore.LastSaveFailed&&_conversionError.Length==0){_studioState.Text=Lang.T("● 配置未保存，请检查磁盘和权限","● Save failed. Check disk and permissions.");_studioState.ForeColor=Assets.ErrRed;}
        if(_studioSection==1&&_studioSensitivity!=null&&!_studioSensitivity.IsDisposed){
            var current=(_freeSensLevel,(int)Math.Round(_adsMultiplier*100),_activePackKey);
            if(_shownTuning==current)return;
            _shownTuning=current;_studioSync=true;try{_studioSensitivity.Value=_freeSensLevel+1;if(!_studioSensitivityNumber!.Editing)_studioSensitivityNumber.Value=_freeSensLevel+1;_studioAdsSlider!.Value=(int)Math.Round(_adsMultiplier*100);if(!_studioAdsNumber!.Editing)_studioAdsNumber.Value=_studioAdsSlider.Value;}finally{_studioSync=false;}foreach(var (b,key) in _studioCurveButtons)Assets.StyleCapsule(b,_activePackKey.EndsWith(key),false);_studioGraph?.Invalidate();}
    }
    private void ReflowHome()
    {
        if(_studioShell==null)return;
        RefreshEditionChrome();
        var sections=StudioSections;
        for(int i=0;i<_studioNav.Count;i++){
            _studioNav[i].Text=sections[i];
            _studioNav[i].AccessibleName=sections[i];
        }
        if(_studioLang!=Lang.En){
            _studioLang=Lang.En;
            QueueStudioRefresh();
        }
        RefreshStudioState();
        foreach(Control shown in _studioContent.Controls)if(shown.Visible)UiLayout.FitText(shown);
    }
    private void RestoreStudioFeelDefaults()
    {
        _shownTuning=null;var defaults=AppSettings.CreateDefault();AppSettings.EnsurePacks(defaults);
        var pack=defaults.Packs.FirstOrDefault(p=>p.Key==_activePackKey)??defaults.Packs.First();
        _masterLeft.LoadShapeFrom(pack.Left.ToCurve(),1f);_masterRight.LoadShapeFrom(pack.Right.ToCurve(),1f);_masterRightAds.LoadShapeFrom(pack.RightAds.ToCurve(),1f);
        _freeSensLevel=defaults.FreeSensLevel;_adsMultiplier=defaults.AdsMultiplier;_fineTuneGains=defaults.FineTuneGains;
        SyncMasterToPack();DeriveAllFromMaster();SaveSettingsNow();RefreshSummary();RefreshStudioState();
    }
    private void RequestStudioReset()
    {
        var confirm=new Form{Text=Lang.T("恢复默认设置","Restore defaults"),Font=StudioTheme.Font()};
        var body=UiLayout.Stack(24);
        UiLayout.Add(body,StudioText(Lang.T("恢复出厂调校？","Restore factory tuning?"),20,true));
        UiLayout.Add(body,StudioText(Lang.T("手感、灵敏度和键位将恢复默认。当前授权与自定义语音库会保留。","Feel, sensitivity and keys will reset. Your license and custom voice library are kept."),11,false,StudioTheme.Muted));
        UiLayout.Add(body,StudioAction(Lang.T("确认恢复默认","Confirm reset"),()=>{ResetToDefaults();confirm.Close();},true));
        UiLayout.Add(body,StudioAction(Lang.T("保留当前设置","Keep current settings"),()=>confirm.Close()));
        confirm.Controls.Add(body);MountStudioForm(confirm);
    }
    internal void MountStudioForm(Form form,string? title=null,bool root=false,bool keepParentOnClose=false)
    {
        
        if(!root){
            _navigationId++;
            _studioContent.BeginSwitch(_pageMotion);
        }
        var wrapper=new TableLayoutPanel{Size=_studioContent.ClientSize,Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Margin=Padding.Empty,Padding=new Padding(Dpi.Px(24),Dpi.Px(16),Dpi.Px(24),Dpi.Px(16)),BackColor=StudioTheme.Background};wrapper.SuspendLayout();wrapper.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));wrapper.RowStyles.Add(new RowStyle(SizeType.AutoSize));wrapper.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        var bar=new TableLayoutPanel{AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=1,Margin=new Padding(0,0,0,Dpi.Px(12))};bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));if(!root)bar.Controls.Add(StudioAction(Lang.T("← 返回","← Back"),()=>form.Close()),0,0);var heading=StudioText(title??form.Text,root?24:16,true);heading.Margin=new Padding(root?0:Dpi.Px(12),Dpi.Px(7),0,0);bar.Controls.Add(heading,1,0);wrapper.Controls.Add(bar,0,0);
        form.TopLevel=false;form.FormBorderStyle=FormBorderStyle.None;form.ControlBox=false;form.MinimumSize=Size.Empty;form.MaximumSize=Size.Empty;form.Dock=DockStyle.Fill;form.Margin=Padding.Empty;StudioTheme.Apply(form);wrapper.Controls.Add(form,0,1);wrapper.ResumeLayout(true);_studioContent.Controls.Add(wrapper);wrapper.SendToBack();_studioForms.Add(form);
        foreach(var button in Descendants(form).OfType<Button>().Where(b=>b.DialogResult!=DialogResult.None))button.Click+=(_,_)=>{if(!form.IsDisposed)form.Close();};
        if(!root)
        {
            // The closing form will no longer have a window handle by the time
            // the deferred Back action runs. Keep its last frame until then.
            form.FormClosing+=(_,e)=>{
                if(e.Cancel || _studioNavigating || _closingInputSession || IsDisposed || Disposing ||
                    _studioContent.Current!=wrapper) return;
                _studioContent.BeginSwitch(_pageMotion);
                int id=_navigationId;
                BeginInvoke(()=>{
                    if(!IsDisposed && !_studioNavigating && _navigationId==id &&
                        !form.IsDisposed && form.Visible) _studioContent.Finish();
                });
            };
        }
        form.FormClosed+=(_,_)=>{
            _studioForms.Remove(form);
            if(_studioNavigating||IsDisposed||Disposing)return;
            int id=_navigationId;
            BeginInvoke(()=>{
                if(IsDisposed||Disposing||_studioNavigating||id!=_navigationId){
                    if(!wrapper.IsDisposed)wrapper.Dispose();
                    return;
                }
                wrapper.Dispose();
                if(_studioForms.Count==0||(!keepParentOnClose&&_studioForms.Count==1&&_studioForms[0] is SettingsForm))
                    ShowStudioSection(_studioSection);
                else{
                    var parent=_studioForms[^1];
                    parent.Parent!.Visible=true;
                    UiLayout.FitText(parent);
                    _studioContent.ShowPage(parent.Parent);
                }
                RefreshSensArea();
            });
        };
        if(root){
            form.Size=new Size(Math.Max(1,wrapper.Width-wrapper.Padding.Horizontal),
                Math.Max(1,wrapper.Height-wrapper.Padding.Vertical-bar.PreferredSize.Height-bar.Margin.Vertical));
            UiLayout.FitText(form);
            form.Show();
        }else{
            form.Show();
            UiLayout.FitText(form);
            _studioContent.ShowPage(wrapper);
        }
    }
    private static IEnumerable<Control> Descendants(Control root){foreach(Control child in root.Controls){yield return child;foreach(var nested in Descendants(child))yield return nested;}}
    [DllImport("user32.dll")]private static extern bool ReleaseCapture();
    [DllImport("user32.dll",EntryPoint="SendMessageW")]private static extern IntPtr StudioSendMessage(IntPtr hWnd,int msg,int wParam,int lParam);
    protected override void WndProc(ref Message m){if(m.Msg==0x219&&_studioShell!=null&&!Disposing&&!IsDisposed&&!_closingInputSession&&!UiPreview.Enabled&&!_deviceRefresh.Enabled)_deviceRefresh.Start();if(m.Msg==0x84&&FormBorderStyle==FormBorderStyle.None&&WindowState==FormWindowState.Normal){base.WndProc(ref m);var pt=PointToClient(new Point(unchecked((short)(long)m.LParam),unchecked((short)((long)m.LParam>>16))));int edge=Dpi.Px(7);bool left=pt.X<edge,right=pt.X>=Width-edge,top=pt.Y<edge,bottom=pt.Y>=Height-edge;if(left||right||top||bottom)m.Result=(IntPtr)(top?(left?13:right?14:12):bottom?(left?16:right?17:15):left?10:11);return;}base.WndProc(ref m);}
}
