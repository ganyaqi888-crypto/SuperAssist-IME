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
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint h,int slot);
    [DllImport("user32.dll")] static extern int SetWindowLongW(nint h,int slot,int value);
    readonly WrapPanel row=new(){Orientation=Orientation.Horizontal};
    readonly Border frame=new(){CornerRadius=new CornerRadius(9),BorderThickness=new Thickness(1),Padding=new Thickness(4,2,4,2)};
    readonly Dictionary<string,Button> keys=new();
    readonly DispatcherTimer timer=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(350)};
    readonly Action<string> open;
    readonly TextBlock hint=new(){FontSize=12,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4,0,6,0)};
    internal BarLayout Layout{get;private set;}=new();
    bool folded,stopped,busy,cancelClick;
    internal DictationReview? Review {get;set;}
    internal event Action<string>? LongDraft;
    BarTarget recording;
    Popup? caption;
    CancellationTokenSource? end,discard;
    long until;
    static SolidColorBrush ColorOf(string c)=>new((Color)ColorConverter.ConvertFromString(c));
    Brush Ink=>ColorOf(Layout.Dark?"#E7EAF2":"#444951");
    readonly bool test;
    public FloatingBar(Action<string> open,bool previewOnly=false)
    {
        test=previewOnly;
        this.open=open;
        Title="超级助手输入法 · 悬浮工具栏";
        ShowInTaskbar=false;ShowActivated=false;Topmost=true;WindowStyle=WindowStyle.None;
        ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Transparent;
        SizeToContent=SizeToContent.WidthAndHeight;WindowStartupLocation=WindowStartupLocation.Manual;
        Content=frame;frame.Child=row;
        SourceInitialized+=(_,_)=>{
            var hwnd=new WindowInteropHelper(this).Handle;
            SetWindowLongW(hwnd,-20,GetWindowLongW(hwnd,-20)|0x08000080);
        };
        PreviewMouseRightButtonUp+=(_,e)=>{
            if(cancelClick){cancelClick=false;e.Handled=true;return;}
            if(!e.Handled){More();e.Handled=true;}
        };
        timer.Tick+=(_,_)=>Poll();
        Apply(test?new():BarLayout.Load());if(!test)timer.Start();
    }
    void Place()
    {
        Rect area=SystemParameters.WorkArea;
        row.MaxWidth=Math.Max(100,area.Width-20);
        frame.Measure(new Size(area.Width,area.Height));
        var w=frame.DesiredSize.Width;var h=frame.DesiredSize.Height;
        Left=Math.Clamp(Layout.X<0 ? area.Right-w-25:Layout.X,area.Left,Math.Max(area.Left,area.Right-w-2));
        Top=Math.Clamp(Layout.Y<0 ? area.Bottom-h-22:Layout.Y,area.Top,Math.Max(area.Top,area.Bottom-h-2));
    }
    internal void Tip(string content)
    {
        hint.Text=content;hint.Visibility=Visibility.Visible;until=Environment.TickCount64+2600;Place();
    }
    Button Key(string text,string title,bool symbol=false)
    {
        Button b=new(){Content=text,Width=Layout.Size,Height=Layout.Size,Padding=new Thickness(0),BorderThickness=new Thickness(0),
            Background=Brushes.Transparent,Foreground=Ink,Focusable=false,ToolTip=title,Cursor=Cursors.Hand,FontSize=Layout.Size*.49,
            FontFamily=new FontFamily(symbol?"Segoe MDL2 Assets":"Microsoft YaHei UI")};
        AutomationProperties.SetName(b,title);
        ToolTipService.SetInitialShowDelay(b,280);
        row.Children.Add(b);return b;
    }
    internal void Apply(BarLayout layout)
    {
        Layout=layout;keys.Clear();row.Children.Clear();
        frame.Background=ColorOf(layout.Dark?"#292F39":"#FAFBFD");
        frame.BorderBrush=ColorOf(layout.Dark?"#535E71":"#DCDDDC");
        hint.Foreground=Ink;hint.Visibility=Visibility.Collapsed;
        var grip=Key("⠿","拖动工具栏");grip.Width=18;grip.Cursor=Cursors.SizeAll;
        grip.PreviewMouseLeftButtonDown+=(_,e)=>{
            e.Handled=true;
            try{DragMove();Layout=Layout with{X=Left,Y=Top};Place();Layout.Save();}catch{Place();}
        };
        foreach(var id in Layout.Order)
        {
            if(folded && id!="translate")continue;
            var item=BarLayout.Tools.Single(t=>t.Id==id);
            var button=Key(item.Icon,item.Label,item.Icon[0]>=0xE000 && item.Icon[0]<0xF900);
            keys[id]=button;
            if(id=="translate"){button.Foreground=ColorOf(layout.Dark?"#A3D4FF":"#0071E3");button.FontWeight=FontWeights.SemiBold;}
            if(id=="punct")button.FontSize=Layout.Size*.38;
            button.Click+=(_,_)=>Run(id);
            if(id=="mic")button.PreviewMouseRightButtonDown+=(_,e)=>{
                if(discard!=null){cancelClick=true;discard.Cancel();e.Handled=true;}
            };
        }
        row.Children.Add(hint);
        Key("⋯","更多工具与自定义").Click+=(_,_)=>More();
        var fold=Key(folded?"›":"‹",folded?"展开":"折叠");fold.Width=21;
        fold.Click+=(_,_)=>{folded=!folded;Apply(Layout);};
        Place();Poll();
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
    void Poll()
    {
        if(stopped||test)return;
        var target=BarTarget.Poll(out int mode);
        if(discard!=null && (target!=recording || !Layout.Enabled || !keys.ContainsKey("mic")))discard.Cancel();
        if(!Layout.Enabled || (Layout.Auto && !target.Active)){
            if(IsVisible)Hide();return;
        }
        if(!IsVisible){Place();Show();}
        if(until<Environment.TickCount64 && hint.Visibility==Visibility.Visible && discard==null){hint.Visibility=Visibility.Collapsed;Place();}
        Set("mode",(mode&1)!=0?"中":"英");
        Set("width",(mode&4)!=0?"●":"◐");
        Set("punct",(mode&2)!=0?"。，":". ,");
        void Set(string name,string text){if(keys.TryGetValue(name,out var b)){b.IsEnabled=target.Active&&!busy&&discard==null;b.Content=target.Active?text:"–";}}
    }
    void Run(string id)
    {
        try
        {
            switch(id){
            case "mode":case "width":case "punct":Toggle(id=="mode"?1u:id=="punct"?2u:3u);break;
            case "mic":Record();break;
            case "emoji":Emoji();break;
            case "folder":
                if(!Directory.Exists(Layout.Folder)){open("layout");return;}
                Process.Start(new ProcessStartInfo(Layout.Folder){UseShellExecute=true});break;
            case "calc":case "memo":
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
    void Emoji()
    {
        var panel=new WrapPanel{Width=240,Background=frame.Background};
        var pop=new Popup{Child=panel,StaysOpen=false,PlacementTarget=frame,Placement=PlacementMode.Top};
        foreach(var icon in "😀 😊 😂 🤣 😅 😍 😎 🥰 😭 😮 😳 🤔 🙏 🤝 👍 👌 👋 💪 🎉 🌹 ❤️ ✅ 🔥 ⭐".Split(' '))
        {
            var b=new Button{Content=icon,Width=40,Height=40,FontSize=20,FontFamily=new FontFamily("Segoe UI Emoji"),Background=Brushes.Transparent,BorderThickness=new Thickness(0),ToolTip="复制表情"};
            b.Click+=(_,_)=>{try{Clipboard.SetText(icon);Tip("已复制");}catch{Tip("剪贴板正忙");}pop.IsOpen=false;};
            panel.Children.Add(b);
        }
        pop.IsOpen=true;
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
            var live=new TextBlock{Text="正在准备麦克风…",TextWrapping=TextWrapping.Wrap,FontSize=15,
                Foreground=SystemParameters.HighContrast?SystemColors.WindowTextBrush:Ink,MaxWidth=340,LineHeight=22};
            caption=new Popup{PlacementTarget=frame,Placement=PlacementMode.Top,VerticalOffset=-6,StaysOpen=true,
                IsHitTestVisible=false,AllowsTransparency=true,Child=new Border{CornerRadius=new CornerRadius(12),
                Background=SystemParameters.HighContrast?SystemColors.WindowBrush:frame.Background,
                BorderBrush=SystemParameters.HighContrast?SystemColors.WindowTextBrush:frame.BorderBrush,BorderThickness=new Thickness(1),
                Padding=new Thickness(14,9,14,10),Child=live},IsOpen=true};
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
        }
    }
    internal static bool Check()
    {
        if(!InputOptions.CheckToggles())return false;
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
            foreach(string name in new[]{"translate","library","clipboard","ink","settings","voice","ocr"}){
                clicked="";
                bar.keys[name].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(clicked!=name)return false;
            }
            bar.folded=true;bar.Apply(config);
            if(bar.keys.Count!=1||!bar.keys.ContainsKey("translate"))return false;
            bar.folded=false;
        }
        return true;
    }
    public void Dispose(){stopped=true;timer.Stop();discard?.Cancel();if(caption!=null)caption.IsOpen=false;Close();}
}
