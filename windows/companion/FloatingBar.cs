using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Runtime.InteropServices;

namespace SuperAssist;

internal sealed class FloatingBar: Window, IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo {public int Size;public MonitorRect Bounds,Work;public uint Flags;}
    [DllImport("user32.dll")] static extern nint MonitorFromPoint(System.Drawing.Point point,uint flags);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window,uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(nint monitor,ref MonitorInfo info);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(nint monitor,int type,out uint x,out uint y);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint h,int slot);
    [DllImport("user32.dll")] static extern int SetWindowLongW(nint h,int slot,int value);
    readonly WrapPanel row=new(){Orientation=Orientation.Horizontal};
    readonly Border frame=new(){BorderThickness=new Thickness(1),Padding=new Thickness(4)};
    readonly Dictionary<string,Button> keys=new();
    readonly DispatcherTimer timer=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(350)};
    readonly Action<string> open;
    readonly TextBlock hint=new(){FontSize=12,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,8,0)};
    internal BarLayout Layout{get;private set;}=new();
    bool folded,stopped,busy,cancelClick,dragging;
    internal DictationReview? Review {get;set;}
    internal event Action<string>? LongDraft;
    BarTarget recording;
    Popup? caption;
    CancellationTokenSource? end,discard;
    long until;
    // The existing toolbar-only dark preference is independent of the app.
    // Override just the resources used by that surface. High contrast wins.
    readonly ResourceDictionary night=new();
    void ApplyAppearance()
    {
        if(!Layout.Dark || SystemParameters.HighContrast){
            Resources.MergedDictionaries.Remove(night);
            return;
        }
        if(night.Count==0){
            void Tone(string key,uint rgb,byte alpha=255){
                var b=new SolidColorBrush(Color.FromArgb(alpha,(byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));
                b.Freeze();night[key]=b;
            }
            Tone("Surface",0x282828);Tone("Ink",0xffffff);Tone("Secondary",0xc5c5c5);
            Tone("Edge",0x505050);Tone("Rule",0x3d3d3d);Tone("Accent",0x60cdff);
            Tone("Disabled",0xa1a1a1);Tone("Selection",0x143f57);
            Tone("Veil",0xffffff,20);Tone("StrongVeil",0xffffff,34);
        }
        if(!Resources.MergedDictionaries.Contains(night))Resources.MergedDictionaries.Add(night);
    }
    static void Surface(Border panel){
        panel.SetResourceReference(Border.BackgroundProperty,"Surface");
        panel.SetResourceReference(Border.BorderBrushProperty,"Edge");
        panel.SetResourceReference(Border.CornerRadiusProperty,"CardRadius");
    }
    readonly ShotShortcut shot=new();
    internal string ShortcutProblem {get;private set;}="";
    internal bool BindShortcut(string value){
        if(test)return true;
        if(stopped)return false;
        var ok=shot.Bind(new WindowInteropHelper(this).EnsureHandle(),value);
        ShortcutProblem=ok?"":"截图快捷键不可用或已被占用，请更换组合键。";
        return ok;
    }
    bool compact;
    readonly bool test;
    public FloatingBar(Action<string> open,bool previewOnly=false)
    {
        test=previewOnly;
        this.open=open;
        Title="超级助手输入法 · 悬浮工具栏";
        ShowInTaskbar=false;ShowActivated=false;Topmost=true;WindowStyle=WindowStyle.None;
        ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Transparent;
        SizeToContent=SizeToContent.WidthAndHeight;WindowStartupLocation=WindowStartupLocation.Manual;
        UseLayoutRounding=true;SnapsToDevicePixels=true;
        Content=frame;frame.Child=row;Surface(frame);
        SetResourceReference(FontFamilyProperty,"StudioFont");
        hint.SetResourceReference(TextBlock.ForegroundProperty,"Secondary");
        AutomationProperties.SetLiveSetting(hint,AutomationLiveSetting.Polite);
        SourceInitialized+=(_,_)=>{
            var hwnd=new WindowInteropHelper(this).Handle;
            SetWindowLongW(hwnd,-20,GetWindowLongW(hwnd,-20)|0x08000080);
            HwndSource.FromHwnd(hwnd)?.AddHook(WindowEvent);
        };
        DpiChanged+=(_,_)=>QueuePlace();
        PreviewMouseRightButtonUp+=(_,e)=>{
            if(cancelClick){cancelClick=false;e.Handled=true;return;}
            if(!e.Handled){More();e.Handled=true;}
        };
        Closing+=(_,e)=>{
            // A host may close its descendant windows before it exits. Keep
            // the original HWND (including its hotkey) until our own shutdown.
            if(stopped || Dispatcher.HasShutdownStarted)return;
            e.Cancel=true;
        };
        Closed+=(_,_)=>Stop();
        timer.Tick+=(_,_)=>Poll();
        Apply(test?new():BarLayout.Load());if(!test){BindShortcut(Layout.CaptureKey);timer.Start();}
    }
    nint WindowEvent(nint hwnd,int message,nint w,nint l,ref bool handled)
    {
        if(message==0x0312 && !stopped && shot.Matches(w)){handled=true;Run("capture");return 0;}
        if(message==0x007e || message==0x001a || message==0x031a)QueuePlace();
        return 0;
    }
    bool placeQueued;
    void QueuePlace()
    {
        if(stopped || dragging || placeQueued)return;
        placeQueued=true;
        Dispatcher.InvokeAsync(()=>{
            placeQueued=false;
            if(stopped || dragging)return;
            ApplyAppearance();
            Place();
        },DispatcherPriority.Loaded);
    }
    Rect WorkArea(bool initial)
    {
        if(test)return SystemParameters.WorkArea;
        var handle=new WindowInteropHelper(this).Handle;
        var dpi=VisualTreeHelper.GetDpi(this);
        double scaleX=dpi.DpiScaleX,scaleY=dpi.DpiScaleY;
        nint monitor;
        if(initial)monitor=MonitorFromPoint(default,1);
        else if(handle!=0 && IsVisible)monitor=MonitorFromWindow(handle,2);
        else monitor=MonitorFromPoint(new System.Drawing.Point(
            (int)Math.Round(Layout.X*scaleX),(int)Math.Round(Layout.Y*scaleY)),2);
        var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
        if(monitor==0 || !GetMonitorInfoW(monitor,ref info))return SystemParameters.WorkArea;
        if(OperatingSystem.IsWindowsVersionAtLeast(6,3) && GetDpiForMonitor(monitor,0,out var x,out var y)==0 && x>0 && y>0)
            (scaleX,scaleY)=(x/96d,y/96d);
        var area=info.Work;
        return new Rect(area.Left/scaleX,area.Top/scaleY,(area.Right-area.Left)/scaleX,(area.Bottom-area.Top)/scaleY);
    }
    void Place()
    {
        // Only (-1,-1) is the original default. Left and upper monitors
        // legitimately have negative work-area and saved coordinates.
        bool initial=Layout.X==-1 && Layout.Y==-1;
        Rect area=WorkArea(initial);
        row.MaxWidth=Math.Max(1,area.Width-20);
        frame.Measure(new Size(area.Width,area.Height));
        var w=frame.DesiredSize.Width;var h=frame.DesiredSize.Height;
        Left=Math.Clamp(initial?area.Right-w-24:Layout.X,area.Left,Math.Max(area.Left,area.Right-w-4));
        Top=Math.Clamp(initial?area.Bottom-h-24:Layout.Y,area.Top,Math.Max(area.Top,area.Bottom-h-4));
    }
    internal void Tip(string content)
    {
        hint.Text=content;hint.Visibility=Visibility.Visible;until=Environment.TickCount64+2600;Place();
    }
    Button Key(string text,string title,bool symbol=false)
    {
        Button b=new(){Content=text,Width=Layout.Size,Height=Layout.Size,MinWidth=0,MinHeight=0,Margin=new Thickness(0),
            Padding=new Thickness(0),BorderThickness=new Thickness(0),Tag="icon",
            Background=Brushes.Transparent,Focusable=false,ToolTip=title,Cursor=Cursors.Hand,
            FontSize=Layout.Size switch{28=>14,42=>18,_=>16}};
        b.SetResourceReference(FontFamilyProperty,symbol?"SymbolFont":"StudioFont");
        b.SetResourceReference(ForegroundProperty,"Ink");
        AutomationProperties.SetName(b,title);
        ToolTipService.SetInitialShowDelay(b,280);
        row.Children.Add(b);return b;
    }
    internal void Apply(BarLayout layout){Rebuild(layout);Poll();}
    void Rebuild(BarLayout layout)
    {
        Layout=layout;keys.Clear();row.Children.Clear();ApplyAppearance();
        hint.Visibility=Visibility.Collapsed;
        var grip=Key("","拖动工具栏",true);grip.Width=20;grip.Cursor=Cursors.SizeAll;
        var dots=new UniformGrid{Rows=3,Columns=2,IsHitTestVisible=false};
        for(int i=0;i<6;i++){
            var dot=new System.Windows.Shapes.Ellipse{Width=2,Height=2,Margin=new Thickness(1.5)};
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Secondary");
            dots.Children.Add(dot);
        }
        grip.Content=dots;
        grip.PreviewMouseLeftButtonDown+=(_,e)=>{
            e.Handled=true;
            dragging=true;
            try{DragMove();Layout=Layout with{X=Left,Y=Top};Place();Layout=Layout with{X=Left,Y=Top};Layout.Save();}
            catch{Place();}
            finally{dragging=false;}
        };
        void Rule(){
            var line=new Border{Width=1,Height=Layout.Size-12,Margin=new Thickness(4,0,4,0),VerticalAlignment=VerticalAlignment.Center};
            line.SetResourceReference(Border.BackgroundProperty,"Rule");
            row.Children.Add(line);
        }
        bool? previousMode=null;
        foreach(var id in Layout.Order)
        {
            if(folded && id!="translate")continue;
            if(compact && id is "mode" or "punct" or "width" or "gloss" or "english")continue;
            var item=BarLayout.Tools.Single(t=>t.Id==id);
            bool mode=id is "width" or "mode" or "punct";
            if(previousMode.HasValue && previousMode!=mode && Layout.Order.Length<=12)Rule();
            previousMode=mode;
            var glyph=id switch{"ink"=>"\uE70F","width"=>"半",_=>item.Icon};
            var button=Key(glyph,item.Label,glyph[0]>=0xE000 && glyph[0]<0xF900);
            keys[id]=button;
            if(id=="translate"){button.SetResourceReference(ForegroundProperty,"Accent");button.FontWeight=FontWeights.SemiBold;}
            if(id=="punct")button.FontSize=layout.Size==28?12:14;
            button.Click+=(_,_)=>Run(id);
            if(id=="mic")button.PreviewMouseRightButtonDown+=(_,e)=>{
                if(discard!=null){cancelClick=true;discard.Cancel();e.Handled=true;}
            };
        }
        row.Children.Add(hint);
        if(!folded && keys.Count>0)Rule();
        Key("\uE712","更多工具与自定义",true).Click+=(_,_)=>More();
        var fold=Key(folded?"\uE76C":"\uE76B",folded?"展开工具栏":"折叠工具栏",true);fold.Width=24;fold.FontSize=12;
        fold.SetResourceReference(ForegroundProperty,"Secondary");
        fold.Click+=(_,_)=>{folded=!folded;Apply(Layout);};
        Place();
    }
    void More()
    {
        var menu=new ContextMenu{PlacementTarget=frame,Placement=PlacementMode.Top};
        void Item(string text,Action action)
        {
            var item=new MenuItem{Header=text}; item.Click+=(_,_)=>Dispatcher.InvokeAsync(action);
            menu.Items.Add(item);
        }
        Item("自定义工具栏…",()=>open("layout"));
        Item("打开翻译",()=>open("translate"));
        menu.Items.Add(new Separator());
        foreach(var t in BarLayout.Tools.Where(t=>t.Id!="translate" && t.Id!="mic" && t.Id!="mode" && t.Id!="width" && t.Id!="punct"))
            Item(t.Label,()=>Run(t.Id));
        menu.Items.Add(new Separator());
        Item("隐藏工具栏",()=>{try{Apply(Layout with{Enabled=false}); Layout.Save();}catch{}});
        menu.IsOpen=true;
    }
    static bool ShouldShow(BarLayout layout,bool active)=>layout.Enabled&&(!layout.Auto||active);
    void Poll()
    {
        if(stopped||test)return;
        var target=BarTarget.Poll(out int mode);
        RefreshTarget(target,mode);
    }
    internal void RefreshTarget(BarTarget target,int mode)
    {
        if(stopped || Dispatcher.HasShutdownStarted)return;
        if(discard!=null && (target!=recording || !Layout.Enabled || !keys.ContainsKey("mic")))discard.Cancel();
        if(!ShouldShow(Layout,target.Active)){
            if(IsVisible)Hide();return;
        }
        if(compact==target.Active && !dragging && !busy && !row.IsMouseCaptureWithin){
            compact=!target.Active;
            Rebuild(Layout);
        }
        if(!IsVisible){Place();Show();}
        if(until<Environment.TickCount64 && hint.Visibility==Visibility.Visible && discard==null){hint.Visibility=Visibility.Collapsed;Place();}
        var chinese=(mode&1)!=0;
        var caps=target.Active && Keyboard.IsKeyToggled(System.Windows.Input.Key.CapsLock);
        Set("mode",chinese?"中":caps?"大":"英",chinese?"中文输入，切换为英文":
            caps?"英文大写锁定，按 Caps Lock 解除。点击切回中文":"英文输入，切换为中文");
        Set("width",(mode&4)!=0?"全":"半",(mode&4)!=0?"全角，切换为半角":"半角，切换为全角");
        Set("punct",(mode&2)!=0?"。，":". ,",(mode&2)!=0?"中文标点，切换为英文标点":"英文标点，切换为中文标点");
        void Set(string name,string text,string title){
            if(!keys.TryGetValue(name,out var b))return;
            b.IsEnabled=target.Active&&!busy&&discard==null;
            b.Content=text;
            string help=target.Active?title:"请先切回输入框";
            if(!Equals(b.ToolTip,help)){b.ToolTip=help;AutomationProperties.SetName(b,help);}
            ToolTipService.SetShowOnDisabled(b,true);
        }
    }
    void Run(string id)
    {
        try
        {
            switch(id){
            case "mode":case "width":case "punct":Toggle(id=="mode"?1u:id=="punct"?2u:3u);break;
            case "mic":Record();break;
            case "symbols":Symbols();break;
            case "emoji":Emoji();break;
            case "folder":
                if(!Directory.Exists(Layout.Folder)){open("layout");return;}
                Process.Start(new ProcessStartInfo(Layout.Folder){UseShellExecute=true});break;
            case "calc":case "systemmemo":
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,id=="calc"?"calc.exe":"notepad.exe")){UseShellExecute=true});break;
            default:open(id);break;
            }
        }
        catch{Tip("工具暂时无法打开");}
    }
    async void Toggle(uint command)
    {
        if(busy)return;
        busy=true;
        try{var t=BarTarget.Poll(out _);if(await Task.Run(()=>t.Toggle(command))<0)Tip("请先切回输入框");}
        catch{Tip("未能切换");}
        finally{busy=false;Poll();}
    }
    void Symbols()
    {
        var target=BarTarget.Poll(out _);
        var surface=new Border{Padding=new Thickness(10),BorderThickness=new Thickness(1)};
        Surface(surface);
        var pop=new Popup{Child=surface,StaysOpen=false,AllowsTransparency=true,VerticalOffset=-4,PlacementTarget=frame,Placement=PlacementMode.Top};
        var probe=Task.Run(()=>target.Active?target.Probe():0u);
        surface.Child=new SymbolPalette(target.Active,async (symbol,copy)=>{
            pop.IsOpen=false;
            try{
                if(copy || !target.Active){
                    Clipboard.SetText(symbol);Tip("已复制 "+symbol);return;
                }
                uint token=await probe;
                if(token==0 || target!=BarTarget.Poll(out _)){
                    Tip("未连接原输入框，右键符号可复制");return;
                }
                bool ok=await Task.Run(()=>target.Commit(token,symbol,CancellationToken.None));
                if(!ok)Tip("未确认写入，请检查输入框");
            }catch{Tip("操作未完成，请检查输入框或剪贴板");}
        });
        pop.IsOpen=true;
    }
    void Emoji()
    {
        var panel=new WrapPanel{Width=240};
        var surface=new Border{Child=panel,Padding=new Thickness(4),BorderThickness=new Thickness(1)};
        Surface(surface);
        var pop=new Popup{Child=surface,StaysOpen=false,AllowsTransparency=true,VerticalOffset=-4,PlacementTarget=frame,Placement=PlacementMode.Top};
        foreach(var icon in "😀 😊 😂 🤣 😅 😍 😎 🥰 😭 😮 😳 🤔 🙏 🤝 👍 👌 👋 💪 🎉 🌹 ❤️ ✅ 🔥 ⭐".Split(' '))
        {
            var b=new Button{Tag="icon",Content=icon,Width=40,Height=40,FontSize=20,Padding=new Thickness(0),
                FontFamily=new FontFamily("Segoe UI Emoji"),Background=Brushes.Transparent,BorderThickness=new Thickness(0),ToolTip="复制表情"};
            AutomationProperties.SetName(b,"复制表情 "+icon);
            b.Click+=(_,_)=>{try{Clipboard.SetText(icon);Tip("已复制");}catch{Tip("剪贴板正忙");}pop.IsOpen=false;};
            panel.Children.Add(b);
        }
        pop.IsOpen=true;
    }
    void MicStatus(bool listening)
    {
        if(!keys.TryGetValue("mic",out var button))return;
        string help=listening?"结束听写，右键取消":"语音输入 · 右键取消";
        button.Content=listening?"\uE71A":"\uE720";
        button.ToolTip=help;
        AutomationProperties.SetName(button,help);
        button.SetResourceReference(ForegroundProperty,listening?"Accent":"Ink");
        if(listening)button.SetResourceReference(BackgroundProperty,"Selection");
        else button.Background=Brushes.Transparent;
    }
    async void Record()
    {
        if(end!=null){end.Cancel();return;}
        var t=BarTarget.Poll(out _);
        if(!t.Active){open("voice");return;}
        recording=t;
        using var finish=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var cancel=new CancellationTokenSource();
        var consent=Review?.Current??default;
        end=finish;discard=cancel;
        uint token=0;
        bool inline=false,committed=false;
        VoicePreview? stream=null;
        try{
            cancel.Token.ThrowIfCancellationRequested();
            (token,inline)=await Task.Run(t.BeginVoice);
            cancel.Token.ThrowIfCancellationRequested();
            if(token==0){Tip("请先结束拼音并取消选区");return;}
            MicStatus(true);
            var live=new TextBlock{Text="正在准备麦克风…",TextWrapping=TextWrapping.Wrap,FontSize=14,
                MaxWidth=340,LineHeight=22};
            live.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
            var bubble=new Border{BorderThickness=new Thickness(1),Padding=new Thickness(12,8,12,8),Child=live};
            Surface(bubble);
            caption=new Popup{PlacementTarget=frame,Placement=PlacementMode.Top,VerticalOffset=-4,StaysOpen=true,
                IsHitTestVisible=false,AllowsTransparency=true,Child=bubble,IsOpen=true};
            IProgress<string> progress=new Progress<string>(part=>{
                if(discard!=cancel||cancel.IsCancellationRequested||finish.IsCancellationRequested||caption==null)return;
                live.Text=(part.Length<=72?part:"…"+part[^(char.IsLowSurrogate(part[^72])?73:72)..]).ReplaceLineEndings(" ");
            });
            string s=await Task.Run(async ()=>{
                using var voice=new LocalDictation(Path.Combine(AppContext.BaseDirectory,"models","paraformer"));
                cancel.Token.ThrowIfCancellationRequested();
                // Loading the model can take several seconds. Revalidate the
                // original caret and input scope immediately before capture.
                if(!t.CheckVoice(token,inline))throw new OperationCanceledException();
                if(inline)progress=stream=new VoicePreview(cancel,
                    text=>t.UpdateVoice(token,text,false,cancel.Token),()=>t.CheckVoice(token,true));
                return await voice.Record(-1,progress,()=>Dispatcher.InvokeAsync(()=>{
                    if(discard==cancel&&!cancel.IsCancellationRequested)
                        live.Text=inline?"实时听写  ·  再点结束，右键取消":"正在听写  ·  再点结束，右键取消";
                }),finish.Token,cancel.Token);
            },cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            s=s.Trim();
            if(s.Length==0){Tip("没有听清");return;}
            if(!finish.IsCancellationRequested || t!=BarTarget.Poll(out _)){Tip("已取消");return;}
            if(stream!=null)await stream.Drain();
            cancel.Token.ThrowIfCancellationRequested();
            // Endpoint recovery may add a final syllable. Keep the complete
            // local draft visible while the optional review is in flight.
            bool showDraft=inline && consent.Service!=null && s.Length<=4096;
            bool ready=showDraft
                ? await Task.Run(()=>t.UpdateVoice(token,DictationReview.Format(s),false,cancel.Token))
                : await Task.Run(()=>t.CheckVoice(token,inline));
            if(!ready)throw new OperationCanceledException();
            cancel.Token.ThrowIfCancellationRequested();
            live.Text=consent.Service==null?"正在整理…":"正在校对整段…";
            var result=await Task.Run(()=>DictationReview.Finish(s,consent,cancel.Token,5500),cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if(t!=BarTarget.Poll(out _))throw new OperationCanceledException();
            string final=(consent.Revoked.IsCancellationRequested?DictationReview.Format(s):result.Text).ReplaceLineEndings(" ");
            if(final.Length>4096){
                if(inline){await Task.Run(()=>t.AbortVoice(token));inline=false;}
                cancel.Token.ThrowIfCancellationRequested();
                LongDraft?.Invoke(final);return;
            }
            committed=await Task.Run(()=>inline?t.UpdateVoice(token,final,true,cancel.Token):t.Commit(token,final,cancel.Token));
            Tip(!committed?"请检查原输入框":result.Warning.Length>0?"保留原听写":"已上屏");
        }catch(OperationCanceledException){Tip("已取消");}
        catch{Tip("请检查麦克风或输入框");}
        finally{
            if(caption!=null)caption.IsOpen=false;
            caption=null;
            if(stream!=null)await stream.DisposeAsync();
            if(inline&&!committed)await Task.Run(()=>t.AbortVoice(token));
            discard=null;end=null;recording=default;
            MicStatus(false);
        }
    }
    internal static bool Check()
    {
        if(!SymbolPalette.Check()||!InputOptions.CheckToggles())return false;
        if(!ShotShortcut.Parse("Ctrl+Shift+F3",out var mods,out var vk)||mods!=6||vk!=114 ||
            ShotShortcut.Parse("A",out _,out _) || ShotShortcut.Parse("Ctrl+F25",out _,out _))return false;
        var previous=new BarLayout{Order=["ink","ocr","translate","voice"]}.Clean();
        if(!previous.Order.SequenceEqual(new[]{"ink","translate","voice"}))return false;
        for(int i=0;i<10000;i++){
            var state=new BarLayout{Enabled=(i&1)!=0,Auto=(i&2)!=0};
            if(ShouldShow(state,(i&4)!=0)!=((i&7) is 1 or 5 or 7))return false;
        }
        string clicked="";
        using var bar=new FloatingBar(id=>clicked=id,true);
        foreach(int size in new[]{28,34,42})foreach(bool dark in new[]{false,true}){
            var config=new BarLayout{Size=size,Dark=dark,Order=BarLayout.Tools.Select(t=>t.Id).Reverse().ToArray()};
            var editor=new BarEditor(bar);
            editor.Fill(config);
            editor.Measure(new Size(680,500));editor.Arrange(new Rect(0,0,680,500));
            bar.Apply(config);
            bar.frame.Measure(new Size(1100,200));
            var bounds=bar.frame.DesiredSize;
            bar.frame.Arrange(new Rect(new Point(),bounds));
            if(bar.keys.Count!=config.Order.Length || bounds.Width<=0 || bounds.Height<=0)return false;
            foreach(string name in new[]{"translate","library","clipboard","ink","settings","voice","memo"}){
                clicked="";
                bar.keys[name].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(clicked!=name)return false;
            }
            bar.compact=true;bar.Apply(config);
            if(bar.keys.Keys.Any(id=>id is "width" or "punct" or "mode") ||
                !bar.keys.ContainsKey("symbols") || !bar.keys.ContainsKey("capture") || !bar.keys.ContainsKey("library"))return false;
            bar.compact=false;
            bar.folded=true;bar.Apply(config);
            if(bar.keys.Count!=1||!bar.keys.ContainsKey("translate"))return false;
            bar.folded=false;
        }
        return true;
    }
    private void Stop()
    {
        if(stopped)return;
        stopped=true;
        timer.Stop();
        var hwnd=new WindowInteropHelper(this).Handle;
        if(!test && hwnd!=0)shot.Bind(hwnd,"");
        discard?.Cancel();
        if(caption!=null)caption.IsOpen=false;
    }
    public void Dispose()
    {
        if(stopped)return;
        Stop();
        Close();
    }
}
