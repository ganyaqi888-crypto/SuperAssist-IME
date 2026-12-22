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
        if(args is ["--lifecycle-test"])return LifecycleTest.Run();
        bool retry=args is ["--recover",var _];
        if(retry){
            if(!int.TryParse(args[1],out int previous)||previous<=0)return 2;
            try{using var prior=Process.GetProcessById(previous);if(!prior.WaitForExit(10000))return 2;}
            catch(ArgumentException){}
            catch(Exception){return 2;}
        }
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SuperAssist.Desktop.Show.130");
        using var translate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SuperAssist.Desktop.Translate.140");
        using var guard = new Mutex(true, @"Local\SuperAssist.Desktop.Single", out bool first);
        if (!first) { if(retry)return 0; if(args.Length==1 && args[0]=="--translate")translate.Set();else signal.Set(); return 0; }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var phase="startup";
        bool exiting=false;
        app.SessionEnding+=(_,_)=>exiting=true;
        app.Exit+=(_,_)=>exiting=true;
        try
        {
            // DeskWindow builds the clipboard and library before Application.Run.
            // Their initial awaits must resume on the owning WPF dispatcher.
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            Appearance.Init();
            var window = new DeskWindow();
            app.MainWindow = window;
            var tr = ThreadPool.RegisterWaitForSingleObject(translate, (_,_)=>app.Dispatcher.InvokeAsync(()=>window.OpenTool("translate")),null,Timeout.Infinite,false);
            var handle = ThreadPool.RegisterWaitForSingleObject(signal, (_,_)=>app.Dispatcher.InvokeAsync(window.Restore),null,Timeout.Infinite,false);
            if(args.Length==1 && args[0]=="--translate")window.OpenTool("translate");
            else if (!retry && (args.Length!=1 || args[0]!="--tray")) window.Restore();
            phase="running";
            try { int result=app.Run();phase="shutdown";return result; }
            finally { tr.Unregister(null); handle.Unregister(null); try{window.Dispose();}catch(Exception cleanup) when(phase=="running"){FailureLog.Record("cleanup",cleanup);} }
        }
        catch (Exception ex)
        {
            FailureLog.Record(phase,ex);
            if(exiting || phase=="shutdown")return 1;
            if(phase=="running" && !retry && Environment.ProcessPath is string exe &&
                Path.GetFileName(exe).Equals("SuperAssist.Settings.exe",StringComparison.OrdinalIgnoreCase)){
                try{
                    using var child=Process.Start(new ProcessStartInfo(exe){
                        UseShellExecute=false,CreateNoWindow=true,
                        ArgumentList={"--recover",Environment.ProcessId.ToString()}});
                    if(child!=null)return 1;
                }catch(Exception recovery){FailureLog.Record("restart",recovery);}
            }
            var reason=phase=="startup"?"桌面助手启动未完成。":"桌面助手运行中断，请重新打开助手。";
            MessageBox.Show(reason+"拼音输入仍可独立使用。"+Environment.NewLine+ex.GetType().Name,"超级助手输入法",MessageBoxButton.OK,MessageBoxImage.Error);
            return 1;
        }
    }
}

internal static class Studio
{
    internal static FrameworkElement Frame(Window window,string name,string glyph,string caption,UIElement content,double width,double height)
    {
        var area=SystemParameters.WorkArea;
        bool settings=content is SettingsView;
        window.Title=name+" · 超级助手输入法";
        window.Width=Math.Min(width,area.Width);window.Height=Math.Min(height,area.Height);
        window.MinWidth=Math.Min(settings?640:Math.Min(width,408),area.Width);
        window.MinHeight=Math.Min(settings?440:content is DockPanel?384:Math.Min(height,358),area.Height);
        window.WindowStartupLocation=WindowStartupLocation.CenterScreen;
        window.UseLayoutRounding=true;
        window.SetResourceReference(Control.FontFamilyProperty,"StudioFont");window.FontSize=14;
        window.SetResourceReference(Control.ForegroundProperty,"Ink");
        window.SetResourceReference(Control.BackgroundProperty,"Canvas");
        var surface=new DockPanel{LastChildFill=true}.Tone(Panel.BackgroundProperty,"Canvas");
        var top=new DockPanel{Margin=new Thickness(12,4,8,4)};
        if(!settings)Fluent.Pin(window,top);
        var icon=Fluent.Symbol(glyph,"Accent",16);icon.Margin=new Thickness(0,0,8,0);
        top.Children.Add(icon);top.Children.Add(Fluent.Label(caption,"Secondary",12));
        DockPanel.SetDock(top,Dock.Top);
        if(settings){
            if(content is SettingsView settingsView)settingsView.BindPin(window);
            surface.Children.Add(content);
        }
        else{
            surface.Children.Add(top);
            surface.Children.Add(new Border{Margin=new Thickness(8,0,8,8),CornerRadius=new CornerRadius(8),Padding=new Thickness(4),Child=content}.Tone(Border.BackgroundProperty,"Surface"));
        }
        WindowPlacement.Bind(window,name);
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
    readonly SettingsView navigation;
    readonly Dictionary<string,Window> tools=new();
    bool exiting;
    readonly InputOptions input=new();
    readonly TranslationPanel translation=new();
    readonly MemoPanel memo;
    readonly LibraryPanel library=new();
    readonly ClipboardPanel clipboard=new();
    readonly VoicePanel voice=new();
    readonly HandwritingPanel ink=new();
    BarTarget inkTarget;
    uint inkToken;
    int inkSession;
    bool inserting;
    readonly TextBlock inkNotice=new TextBlock{FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8,0,8,4)}.Tone(TextBlock.ForegroundProperty,"Secondary");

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
        Register("clipboard","剪贴板","\uE77F","文字、图片、视频与文件",clipboard,364,360);
        Register("library","资料库","\uE8B7","常用话术、图片、视频与文件",library,405,420);
        memo=new MemoPanel(library,()=>translation.SavedProfile);
        Register("memo","记事本","\uE70B","自动保存到常用资料库",memo,384,418);
        Register("voice","语音听写","\uE720","本机听写  ·  实时中英互译",voice,480,480);
        var paper=Studio.InkHost(ink,inkNotice);
        clipboard.CaptureAttachment=library.CaptureAttachment;
        clipboard.DownloadAttachmentAsync=library.DownloadClipboardAttachmentAsync;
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
        voice.Recognized+=Translate;
        voice.Configure+=()=>{OpenTool("translate");translation.ConfigureAi();};
        translation.ProfileChanged+=voice.SetProfile;
        voice.SetProfile(translation.SavedProfile);
        bar.Review=voice.Review;
        bar.LongDraft+=s=>{OpenTool("voice");voice.Append(s);};
        Item("截图与标注","capture");Item("附件剪贴板","archive");Item("翻译剪贴板文字","cliptranslate");
        menu.Items.Add(new Forms.ToolStripSeparator());
        Item("输入法设置","settings");Item("自定义工具栏","layout");
        menu.Items.Add("退出桌面助手",null,(_,_)=>Dispatcher.InvokeAsync(Exit));
        tray=new Forms.NotifyIcon{Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)??System.Drawing.SystemIcons.Application,
            Text="超级助手输入法 · 双击设置，右键选工具",ContextMenuStrip=menu,Visible=true};
        memo.Notify=title=>tray.ShowBalloonTip(10000,"记事本 · 日程提醒",title,Forms.ToolTipIcon.Info);
        tray.BalloonTipClicked+=(_,_)=>Dispatcher.InvokeAsync(()=>{OpenTool("memo");memo.Agenda();});
        tray.DoubleClick+=(_,_)=>Dispatcher.InvokeAsync(Restore);
        Appearance.Tray(menu);
        navigation=new SettingsView(input,layout,Help(),()=>layout.Fill(bar.Layout),OpenTool,Exit);
        Content=Studio.Frame(this,"输入法设置","\uE713","超级助手输入法",navigation,894,684);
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
    internal static void PrepareInkWindow(Window w)
    {
        w.Topmost=true;
        if(w.WindowState!=WindowState.Normal)w.WindowState=WindowState.Normal;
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
        var area=Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        PrepareInkWindow(w);
        if(!w.IsVisible){
            w.ShowActivated=!linked;
            w.Show();
        }
        // Physical screen coordinates keep the pad on the invoking monitor.
        // Preserve focus so a stroke can still commit into the original editor.
        const uint noSizeActivate=0x0001|0x0010;
        var handle=new WindowInteropHelper(w).Handle;
        bool RaisePad(){
            var dpi=VisualTreeHelper.GetDpi(w);
            int x=area.Left+Math.Max(0,(area.Width-(int)Math.Ceiling(w.ActualWidth*dpi.DpiScaleX))/2);
            int y=area.Top+Math.Max(0,(area.Height-(int)Math.Ceiling(w.ActualHeight*dpi.DpiScaleY))/2);
            return SetWindowPos(handle,-1,x,y,0,0,noSizeActivate);
        }
        if(!RaisePad()){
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
        if(id=="capture"){CaptureTool.Open(Translate);return;}
        if(id=="ink"){OpenInk();return;}
        if(id=="cliptranslate"){TranslateClipboard();return;}
        if(id=="archive"){library.ShowAttachments();id="library";}
        else if(id=="library")library.ShowLibrary();
        if(tools.TryGetValue(id,out var win)){
            Studio.Reveal(win);if(id=="translate")translation.FocusDraft();return;
        }
        if(id=="api"){OpenTool("translate");translation.ConfigureAi();return;}
        navigation.Select(id=="layout"?2:0);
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
    internal static UIElement Help()
    {
        var wrap=new StackPanel();
        foreach(var s in new[]{
            "用 Win + 空格切换输入法。选词使用数字键或鼠标，按 - 和 = 翻页。切换到其他输入法后仍可单独使用本助手。",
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
        memo.Dispose();translation.Dispose();voice.Dispose();clipboard.Dispose();library.Dispose();ink.Dispose();
    }
}
