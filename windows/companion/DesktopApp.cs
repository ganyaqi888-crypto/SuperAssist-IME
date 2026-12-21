using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace SuperAssist;

internal static class DesktopApp
{
    [STAThread]
    public static int Main(string[] args)
    {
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
                if (!HistoryImport.SelfTest() || !BarLayout.Test() || !LocalUpgrade.Test())return 4;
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

internal sealed class DeskWindow : Window, IDisposable
{
    readonly Forms.NotifyIcon tray;
    readonly FloatingBar bar;
    readonly BarEditor layout;
    readonly Grid pages=new();
    readonly List<Button> links=new();
    readonly TextBlock heading=new(){FontSize=23,FontWeight=FontWeights.SemiBold};
    readonly List<UIElement> panels=new();
    bool exiting;
    static SolidColorBrush ColorOf(string hex)=>new((Color)ColorConverter.ConvertFromString(hex));
    readonly InputOptions input=new();
    readonly TranslationPanel translation=new();
    readonly LibraryPanel library=new();
    readonly ClipboardPanel clipboard=new();
    readonly VoicePanel voice=new();
    public DeskWindow()
    {
        Title="超级助手输入法  ·  SuperAssist IME";
        Width=1120; Height=780; MinWidth=860; MinHeight=540;
        MaxHeight=SystemParameters.WorkArea.Height; MaxWidth=SystemParameters.WorkArea.Width;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        FontFamily=new FontFamily("Microsoft YaHei UI"); FontSize=14;
        var shell=new DockPanel {Background=ColorOf("#F5F7FB")};
        var rail=new DockPanel {Background=ColorOf("#17263F"),Width=178};
        var nav=new StackPanel {Margin=new Thickness(12,22,12,8)};
        nav.Children.Add(new TextBlock {Text="超级助手输入法",FontSize=18,FontWeight=FontWeights.Bold,Margin=new Thickness(8,0,0,3),Foreground=Brushes.White});
        nav.Children.Add(new TextBlock {Text="SuperAssist IME   1.4",FontSize=12,Margin=new Thickness(8,0,0,24),Foreground=ColorOf("#AFCCF3")});
        var bottom=new StackPanel{Margin=new Thickness(14)};
        var pin=new CheckBox{Content="窗口置顶",Foreground=Brushes.White,Margin=new Thickness(6,4,0,12)};
        pin.Click+=(_,_)=>Topmost=pin.IsChecked==true;
        bottom.Children.Add(pin);
        var exit=new Button{Content="退出桌面助手",Padding=new Thickness(4,6,4,6)};
        exit.Click+=(_,_)=>Exit();
        bottom.Children.Add(exit);
        DockPanel.SetDock(bottom,Dock.Bottom);rail.Children.Add(bottom);rail.Children.Add(nav);
        DockPanel.SetDock(rail,Dock.Left);shell.Children.Add(rail);
        var body=new DockPanel{Margin=new Thickness(22,18,22,20)};
        var head=new DockPanel{Margin=new Thickness(0,0,0,14)};
        var quick=new Button{Content="翻译剪贴板文字",Padding=new Thickness(12,5,12,5),ToolTip="只在点击后读取，默认使用本地模型"};
        quick.Click+=(_,_)=>TranslateClipboard();
        DockPanel.SetDock(quick,Dock.Right);head.Children.Add(quick);head.Children.Add(heading);
        DockPanel.SetDock(head,Dock.Top);body.Children.Add(head);
        body.Children.Add(new Border{Child=pages,Padding=new Thickness(14),Background=Brushes.White,CornerRadius=new CornerRadius(10)});
        shell.Children.Add(body);Content=shell;
        bar=new FloatingBar(OpenTool);
        layout=new BarEditor(bar);
        var scan=new ScanPanel();
        scan.Translate+=Translate;
        voice.Recognized+=Translate;
        void Add(string name,UIElement panel)
        {
            int i=links.Count;
            var b=new Button{Content=name,Padding=new Thickness(14,10,6,10),Foreground=Brushes.White,BorderThickness=new Thickness(0),
                HorizontalContentAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,2,0,2)};
            b.Click+=(_,_)=>{Select(i);if(i==6)layout.Fill(bar.Layout);}; nav.Children.Add(b);links.Add(b);
            panel.Visibility=Visibility.Collapsed; panels.Add(panel);pages.Children.Add(panel);
        }
        Add("输入与学习",input);Add("剪贴板",clipboard);Add("资料库与附件",library);
        Add("翻译与 AI",translation);Add("语音听写",voice);Add("图片识字",scan);
        Add("自定义工具栏",layout);
        Add("帮助与隐私",Help());
        Select(0);
        var menu=new Forms.ContextMenuStrip();
        for(int i=0;i<links.Count;i++)
        {
            var index=i;
            menu.Items.Add((string)links[i].Content,null,(_,_)=>Dispatcher.InvokeAsync(()=>{Select(index); if(index==2)library.ShowLibrary();if(index==6)layout.Fill(bar.Layout); Restore();if(index==3)translation.FocusDraft();}));
        }
        menu.Items.Add("附件剪贴板",null,(_,_)=>Dispatcher.InvokeAsync(()=>{Select(2);library.ShowAttachments();Restore();}));
        menu.Items.Add("翻译剪贴板文字",null,(_,_)=>Dispatcher.InvokeAsync(TranslateClipboard));
        menu.Items.Add("退出桌面助手",null,(_,_)=>Dispatcher.InvokeAsync(Exit));
        tray=new Forms.NotifyIcon{Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)??System.Drawing.SystemIcons.Application,
            Text="超级助手输入法 · 双击打开，右键选工具",ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=(_,_)=>Dispatcher.InvokeAsync(Restore);
        Closing+=(_,e)=>{if(!exiting){e.Cancel=true; Hide();}};
        KeyDown+=(_,e)=>{if(e.Key==Key.Escape && !Topmost)Hide();};
        Application.Current.SessionEnding+=(_,_)=>exiting=true;
    }
    public void OpenTool(string id)
    {
        if(id is "gloss" or "english"){if(!input.Toggle(id)){Select(0);Restore();}else bar.Tip(input.LastNotice);return;}
        if(id=="cliptranslate"){TranslateClipboard();return;}
        Select(id switch{"clipboard"=>1,"archive" or "library"=>2,"translate"=>3,"voice"=>4,"ocr"=>5,"layout"=>6,_=>0});
        if(id=="archive")library.ShowAttachments();
        if(id=="library")library.ShowLibrary();
        if(id=="layout")layout.Fill(bar.Layout);
        Restore();
        if(id=="translate")translation.FocusDraft();
    }
    void Translate(string text){Select(3);Restore();translation.PreviewDraft(text);}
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
    void Select(int n)
    {
        for(int i=0;i<links.Count;i++)
        {
            links[i].Background=i==n?ColorOf("#275A99"):Brushes.Transparent;
            panels[i].Visibility=i==n?Visibility.Visible:Visibility.Collapsed;
        }
        heading.Text=(string)links[n].Content;
    }
    public void Restore(){Show();if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();}
    void Exit(){exiting=true; Application.Current.Shutdown();}
    public void Dispose()
    {
        bar.Dispose();
        tray.Visible=false;tray.ContextMenuStrip?.Dispose();tray.Icon?.Dispose();tray.Dispose();
        foreach(var panel in panels)if(panel is IDisposable disposable)disposable.Dispose();
    }
}
