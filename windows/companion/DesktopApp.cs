using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace SuperAssist;

internal static class DesktopApp
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args.Length==1&&args[0]=="--studio-test")return StudioTest.Check();
        if (args.Length==1 && args[0]=="--migrate-legacy")return LocalUpgrade.UserData();
        if (args.Length==1 && args[0]=="--verify-legacy")return LocalUpgrade.UserData(true);
        if (args.Length==1 && args[0]=="--local-index")return LocalUpgrade.LocalIndex();
        if (args.Length==1 && args[0]=="--bar-test"){
            try {return FloatingBar.Check()?0:6;}
            catch(Exception e){Console.Error.WriteLine(e);return 7;}
        }
        // Offline packaging check. Never attach to the live clipboard, UI, sync or account.
        if (args.Length==1 && args[0]=="--self-test")
        {
            try
            {
                using var t=new DraftTranslator(Path.Combine(AppContext.BaseDirectory,"models"));
                using var time=new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var en=t.Offline("谢谢你。",TranslationMode.Auto,time.Token).GetAwaiter().GetResult();
                var zh=t.Offline("Thank you.",TranslationMode.Auto,time.Token).GetAwaiter().GetResult();
                if (!en.Contains("thank",StringComparison.OrdinalIgnoreCase) || !zh.Contains("谢"))return 2;
                if (!HistoryImport.SelfTest() || !BarLayout.Test() || !LocalUpgrade.Test() || !InputOptions.CheckToggles())return 4;
                if (DraftReview.Check("不含税", "Tax included").Length==0)return 3;
                return 0;
            }
            catch(Exception e) { Console.Error.WriteLine(e);return 1; }
        }
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SuperAssist.Desktop.Show.130");
        using var translate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SuperAssist.Desktop.Translate.140");
        using var guard = new Mutex(true, @"Local\SuperAssist.Desktop.Single", out bool first);
        if (!first) { if(args.Length==1 && args[0]=="--translate")translate.Set();else signal.Set(); return 0; }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            var window = new DeskWindow();
            app.MainWindow = window;
            var tr = ThreadPool.RegisterWaitForSingleObject(translate, (_,_)=>app.Dispatcher.InvokeAsync(()=>window.OpenTool("translate")),null,Timeout.Infinite,false);
            var handle = ThreadPool.RegisterWaitForSingleObject(signal, (_,_)=>app.Dispatcher.InvokeAsync(window.Restore),null,Timeout.Infinite,false);
            if(args.Length==1 && args[0]=="--translate")window.OpenTool("translate");
            else if (args.Length!=1 || args[0]!="--tray") window.Restore();
            try { return app.Run(); }
            finally { tr.Unregister(null); handle.Unregister(null); window.Dispose(); }
        }
        catch (Exception ex)
        {
            MessageBox.Show("桌面助手启动失败，请检查安装组件。拼音输入仍可独立使用。\n"+ex.GetType().Name,"超级助手输入法",MessageBoxButton.OK,MessageBoxImage.Error);
            return 1;
        }
    }
}

internal static class Studio
{
    internal static SolidColorBrush Paint(string hex)=>new((Color)ColorConverter.ConvertFromString(hex));
    internal static FrameworkElement Frame(Window window,string name,string glyph,string caption,UIElement content,double width,double height)
    {
        var area=SystemParameters.WorkArea;
        window.Title=name+" · 超级助手输入法";
        window.Width=Math.Min(width,area.Width);window.Height=Math.Min(height,area.Height);
        bool compact=width<=410;
        window.MinWidth=Math.Min(compact?width:405,area.Width);window.MinHeight=Math.Min(310,area.Height);
        window.WindowStartupLocation=WindowStartupLocation.CenterScreen;
        window.FontFamily=new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI");window.FontSize=14;
        var surface=new DockPanel{LastChildFill=true,Background=SystemColors.WindowBrush};
        if(!SystemParameters.HighContrast){
            surface.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/SuperAssist.Settings;component/Studio.xaml",UriKind.Relative)});
            surface.Background=Paint("#F5F5F7"); window.Foreground=Paint("#1D1D1F");
        }
        var top=new DockPanel{Margin=compact?new Thickness(12,5,12,5):new Thickness(18,14,20,12)};
        var pin=new CheckBox{Content="置顶",VerticalAlignment=VerticalAlignment.Center};
        pin.Click+=(_,_)=>window.Topmost=pin.IsChecked==true;
        DockPanel.SetDock(pin,Dock.Right);top.Children.Add(pin);
        top.Children.Add(new Border{Width=compact?28:40,Height=compact?28:40,CornerRadius=new CornerRadius(12),Background=Paint("#E4F0FF"),
            Margin=new Thickness(0,0,12,0),Child=new TextBlock{Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),
            FontSize=20,Foreground=Paint("#0071E3"),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}});
        top.Children.Add(new StackPanel{Children={
            new TextBlock{Text=name,Margin=new Thickness(0,compact?3:0,0,0),FontSize=compact?15:18,FontWeight=FontWeights.SemiBold},
            new TextBlock{Visibility=compact?Visibility.Collapsed:Visibility.Visible,Text=caption,FontSize=12,Margin=new Thickness(0,2,0,0),TextWrapping=TextWrapping.Wrap,Foreground=SystemParameters.HighContrast?SystemColors.WindowTextBrush:Paint("#565B66")}}});
        DockPanel.SetDock(top,Dock.Top);surface.Children.Add(top);
        surface.Children.Add(new Border{Margin=compact?new Thickness(7,0,7,7):new Thickness(12,0,12,12),Background=SystemColors.WindowBrush,CornerRadius=new CornerRadius(12),Padding=new Thickness(4),Child=content});
        window.IsVisibleChanged+=(_,_)=>{
            if(!window.IsVisible||SystemParameters.HighContrast||!SystemParameters.ClientAreaAnimation)return;
            var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
            var slide=new TranslateTransform();
            surface.RenderTransform=slide;
            slide.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(5,0,TimeSpan.FromMilliseconds(155)){EasingFunction=ease,FillBehavior=FillBehavior.Stop});
            surface.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0.8,1,TimeSpan.FromMilliseconds(125)){FillBehavior=FillBehavior.Stop});
        };
        return surface;
    }
    internal static DockPanel InkHost(HandwritingPanel ink,TextBlock notice)
    {
        var paper=new DockPanel();
        DockPanel.SetDock(notice,Dock.Bottom);paper.Children.Add(notice);paper.Children.Add(ink);
        return paper;
    }
    internal static void Reveal(Window w)
    {
        if(!w.IsVisible)w.Show();
        if(w.WindowState==WindowState.Minimized)w.WindowState=WindowState.Normal;
        w.Activate();
    }
}

internal sealed class DeskWindow : Window, IDisposable
{
    readonly Forms.NotifyIcon tray;
    readonly FloatingBar bar;
    readonly BarEditor layout;
    readonly TabControl tabs=new(){BorderThickness=new Thickness(0),Padding=new Thickness(6,12,6,6)};
    readonly Dictionary<string,Window> tools=new();
    bool exiting;
    readonly InputOptions input=new();
    readonly TranslationPanel translation=new();
    readonly LibraryPanel library=new();
    readonly ClipboardPanel clipboard=new();
    readonly VoicePanel voice=new();
    readonly ScanPanel scan=new();
    readonly HandwritingPanel ink=new();
    BarTarget inkTarget;
    uint inkToken;
    int inkSession;
    bool inserting;
    readonly TextBlock inkNotice=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(14,2,8,4),
        Foreground=SystemParameters.HighContrast?SystemColors.WindowTextBrush:Studio.Paint("#565B66")};

    public DeskWindow()
    {
        bar=new FloatingBar(OpenTool);
        layout=new BarEditor(bar);
        var menu=new Forms.ContextMenuStrip();
        void Item(string name,string id)=>menu.Items.Add(name,null,(_,_)=>Dispatcher.InvokeAsync(()=>OpenTool(id)));
        void Register(string id,string title,string icon,string note,UIElement panel,double w,double h)
        {
            var win=new Window();
            win.Content=Studio.Frame(win,title,icon,note,panel,w,h);
            Lifecycle(win);
            tools.Add(id,win);Item(title,id);
        }
        Register("translate","翻译","\uE8C1","离线中英互译  /  AI 多语言校译",translation,410,430);
        Register("clipboard","剪贴板","\uE77F","本次会话的文字记录  ·  双击复制",clipboard,364,360);
        Register("library","资料库","\uE8B7","常用话术、图片、视频与文件",library,405,420);
        Register("voice","语音听写","\uE720","本机实时识别  ·  单次最长 5 分钟",voice,570,495);
        Register("ocr","图片识字","\uE722","提取图片文字，支持转到翻译",scan,620,560);
        var paper=Studio.InkHost(ink,inkNotice);
        clipboard.CaptureAttachment=library.CaptureAttachment;
        Register("ink","鼠标手写","\uEDC6","简体中文  ·  本机识别",paper,370,422);
        var handwriting=tools["ink"];
        handwriting.SourceInitialized+=(_,_)=>{
            var handle=new WindowInteropHelper(handwriting).Handle;
            HwndSource.FromHwnd(handle)?.AddHook(KeepWritingFocus);
        };
        handwriting.IsVisibleChanged+=(_,_)=>{if(!handwriting.IsVisible)ReleaseInkTarget();};
        handwriting.Activated+=(_,_)=>{
            if(inkTarget.Active)ReleaseInkTarget();
        };
        ink.CommitRequested+=InsertInk;
        clipboard.AttachmentsRequested+=()=>OpenTool("archive");
        scan.Translate+=Translate;voice.Recognized+=Translate;
        voice.Configure+=()=>{OpenTool("translate");translation.ConfigureAi();};
        translation.ProfileChanged+=voice.SetProfile;
        voice.SetProfile(translation.SavedProfile);
        bar.Review=voice.Review;
        bar.LongDraft+=s=>{OpenTool("voice");voice.Append(s);};
        Item("附件剪贴板","archive");Item("翻译剪贴板文字","cliptranslate");
        menu.Items.Add(new Forms.ToolStripSeparator());
        Item("输入法设置","settings");Item("自定义工具栏","layout");
        menu.Items.Add("退出桌面助手",null,(_,_)=>Dispatcher.InvokeAsync(Exit));
        tray=new Forms.NotifyIcon{Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)??System.Drawing.SystemIcons.Application,
            Text="超级助手输入法 · 双击设置，右键选工具",ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=(_,_)=>Dispatcher.InvokeAsync(Restore);
        void Tab(string label,UIElement page)=>tabs.Items.Add(new TabItem{Header=label,Content=page,Padding=new Thickness(14,7,14,7)});
        Tab("输入与学习",input);Tab("悬浮工具栏",layout);Tab("帮助与隐私",Help());
        tabs.SelectionChanged+=(_,e)=>{if(e.OriginalSource==tabs&&tabs.SelectedIndex==1)layout.Fill(bar.Layout);};
        var root=new DockPanel{Margin=new Thickness(11)};
        var footer=new DockPanel{Margin=new Thickness(3,9,3,0)};
        var quit=new Button{Content="退出助手"};
        quit.Click+=(_,_)=>Exit();DockPanel.SetDock(quit,Dock.Right);footer.Children.Add(quit);
        footer.Children.Add(new TextBlock{Text="点悬浮栏「⋯」或右键托盘图标，单独打开工具。",VerticalAlignment=VerticalAlignment.Center,
            FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,6,0)});
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);root.Children.Add(tabs);
        Content=Studio.Frame(this,"输入法设置","\uE713","超级助手输入法  ·  SuperAssist IME",root,718,630);
        Lifecycle(this);
        Application.Current.SessionEnding+=(_,_)=>exiting=true;
    }
    void Lifecycle(Window w)
    {
        w.Closing+=(_,e)=>{if(!exiting){e.Cancel=true;w.Hide();}};
        w.KeyDown+=(_,e)=>{if(e.Key==Key.Escape&&!e.Handled)w.Hide();};
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);

    void ReleaseInkTarget(string notice="可独立手写，复制后粘贴到输入框。")
    {
        ++inkSession;
        inkTarget=default;
        inkToken=0;
        ink.SetTarget(false,false);
        inkNotice.Text=notice;
    }
    nint KeepWritingFocus(nint hwnd,int msg,nint wp,nint lp,ref bool handled)
    {
        // Protect the destination even on the first stroke while Probe is pending.
        if(msg!=0x21||!inkTarget.Active||BarTarget.Poll(out _)!=inkTarget)return 0;
        handled=true;
        return 3; // MA_NOACTIVATE
    }
    void OpenInk()
    {
        var w=tools["ink"];
        var target=BarTarget.Poll(out _);
        var linked=target.Active && target.Voice!=0 && target.Window!=new WindowInteropHelper(w).Handle;
        ReleaseInkTarget();
        if(linked){
            inkTarget=target;
            ink.SetTarget(true,false);
            inkNotice.Text="正在确认原输入框…";
        }
        int session=inkSession;
        if(w.WindowState==WindowState.Minimized || (linked&&!w.IsVisible&&w.WindowState==WindowState.Maximized))
            w.WindowState=WindowState.Normal;
        if(!w.IsVisible){
            w.ShowActivated=!linked;
            w.Show();
        }
        // Show() alone leaves an inactive or already visible tool behind the editor.
        // Raise only our own window without changing the user's pin or keyboard focus.
        const uint noMoveSizeActivate=0x0002|0x0001|0x0010;
        if(!SetWindowPos(new WindowInteropHelper(w).Handle,w.Topmost?-1:0,0,0,0,0,noMoveSizeActivate)){
            ReleaseInkTarget();
            linked=false;
        }
        if(!linked){
            if(w.Activate())ink.FocusPad();
            return;
        }
        if(session==inkSession)_=ProbeInk(target,session,false);
    }
    async Task ProbeInk(BarTarget target,int session,bool sent)
    {
        uint generation;
        try{ generation=await Task.Run(target.Probe); }
        catch{generation=0;}
        var w=tools["ink"];
        if(session!=inkSession||!w.IsVisible)return;
        bool current=target==BarTarget.Poll(out _);
        if(!current||generation==0){
            ReleaseInkTarget(sent?"已上屏。再次点击「写」可连接输入框。":"未连接输入框，可复制后粘贴。");
            if(current&&!sent&&w.Activate())ink.FocusPad();
            return;
        }
        inkToken=generation;
        ink.SetTarget(true,true);
        inkNotice.Text=sent?"已上屏，可继续书写。":"点「上屏」写入原输入框。切换后请重开手写。";
    }
    async void InsertInk(string text)
    {
        if(inserting)return;
        int session=inkSession;
        var target=inkTarget;
        var token=inkToken;
        if(token==0||target!=BarTarget.Poll(out _)||text.Length>4096){
            ReleaseInkTarget("原输入框已失效，请复制或再点「写」。");return;
        }
        inserting=true;
        inkToken=0;
        ink.SetTarget(true,false);
        inkNotice.Text="正在写入…";
        bool ok;
        try{
            ok=await Task.Run(()=>target.Commit(token,text,CancellationToken.None));
        }
        catch{ok=false;}
        finally{inserting=false;}
        if(session!=inkSession)return;
        if(!ok){ReleaseInkTarget("未确认写入，请先检查原输入框。");return;}
        ink.Confirm(text);
        await ProbeInk(target,session,true);
    }
    public void OpenTool(string id)
    {
        if(id is "gloss" or "english"){if(!input.Toggle(id))OpenTool("settings");else bar.Tip(input.LastNotice);return;}
        if(id=="ink"){OpenInk();return;}
        if(id=="cliptranslate"){TranslateClipboard();return;}
        if(id=="archive"){library.ShowAttachments();id="library";}
        else if(id=="library")library.ShowLibrary();
        if(tools.TryGetValue(id,out var win)){
            Studio.Reveal(win);if(id=="translate")translation.FocusDraft();return;
        }
        tabs.SelectedIndex=id=="layout"?1:0;
        Restore();
    }
    void Translate(string text){OpenTool("translate");translation.PreviewDraft(text);}
    void TranslateClipboard()
    {
        try
        {
            var s=System.Windows.Clipboard.GetText();
            if(string.IsNullOrWhiteSpace(s)||s.Length>50000){MessageBox.Show("请复制 1 至 50,000 个字符的文字。");return;}
            Translate(s);
        }
        catch(System.Runtime.InteropServices.COMException){MessageBox.Show("剪贴板正忙，稍后重试。");}
    }
    UIElement Help()
    {
        var wrap=new StackPanel();
        foreach(var s in new[]{
            "用 Win + 空格切换输入法。选词使用数字键或鼠标，逗号和句号翻页。切换到其他输入法后仍可单独使用本助手。",
            "关闭窗口会最小化到通知区。右键通知区图标可直接打开资料库、听写和翻译，退出助手不会停用拼音。后台同步需要保持助手运行。",
            "在自定义工具栏页面选择常用工具，用箭头调序。点击悬浮栏的「译」打开翻译。麦克风在原输入框听写，右键取消。",
            "文字剪贴板、附件和资料库单独开启。只配对自己的设备。开启后复制的内容可能传到其他设备或网盘，包括客户信息。",
            "离线翻译只处理工具框里输入的文字。把草稿发给 AI 前，请确认服务地址和数据权限。发报价时核对金额、币种、数量和否定条件。",
            "本机学习记录与旧公开版使用同一存储位置。不会自动导入其他输入法的私人数据。卸载不会自动删除本机用户目录。"})
            wrap.Children.Add(new TextBlock{Text=s,Margin=new Thickness(6,8,6,12),TextWrapping=TextWrapping.Wrap,LineHeight=24});
        return new ScrollViewer{Content=wrap};
    }
    public void Restore()=>Studio.Reveal(this);
    void Exit(){exiting=true;Application.Current.Shutdown();}
    public void Dispose()
    {
        bar.Dispose();
        tray.Visible=false;tray.ContextMenuStrip?.Dispose();tray.Icon?.Dispose();tray.Dispose();
        translation.Dispose();voice.Dispose();clipboard.Dispose();library.Dispose();scan.Dispose();ink.Dispose();
    }
}
