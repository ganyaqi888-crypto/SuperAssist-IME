#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SuperAssist;

public sealed partial class ClipboardPanel
{
    private readonly DockPanel main=new(),settings=new(){Visibility=Visibility.Collapsed};
    private readonly ScrollViewer pairing=new(){Visibility=Visibility.Collapsed,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Grid pages=new();
    private readonly StackPanel empty=new(){VerticalAlignment=VerticalAlignment.Center};
    private readonly ListBox history=new(){BorderThickness=new Thickness(0),Padding=new Thickness(0),
        Background=Brushes.Transparent,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    private readonly TextBox filter=new(){ToolTip="搜索文字记录  (Ctrl+F)",Padding=new Thickness(32,4,32,4)};
    private readonly TextBlock emptyIcon=Glyph("\uE77F",24),emptyTitle=Label("",16),emptyHint=Label("",12,"Secondary");
    private readonly TextBlock status=Label("",12,"Secondary"),summary=Label("",12,"Secondary"),count=Label("",12,"Secondary");
    private readonly TextBlock connection=Label(""),fileStatus=Label("附件直传已关闭",12,"Secondary");
    private readonly TextBlock lanState=Label("",12,"Secondary"),davState=Label("",12,"Secondary");
    private readonly DispatcherTimer searchDelay=new(){Interval=TimeSpan.FromMilliseconds(140)};
    private readonly DispatcherTimer feedbackTimer=new(){Interval=TimeSpan.FromSeconds(6)};
    private readonly ProgressBar progress=new(){IsIndeterminate=true,Visibility=Visibility.Collapsed,Margin=new Thickness(32,12,32,0)};
    private readonly CheckBox local=Toggle("本次记录文字、图文、截图和文件路径"),lan=Toggle("局域网文字同步"),dav=Toggle("WebDAV 文字同步");
    private readonly CheckBox send=new(){Content="发送电脑文字"},receive=new(){Content="接收并写入系统剪贴板"};
    private readonly PasswordBox code=new(){MaxLength=4096,MinHeight=32};
    private readonly ComboBox network=new(),paired=new();
    private readonly Image qr=new(){Width=171,Height=171,Visibility=Visibility.Collapsed};
    private readonly Button approve=new(){Visibility=Visibility.Collapsed,Tag="primary"};
    private Button copy=null!,configure=null!,more=null!,reset=null!,revoke=null!,next=null!,pause=null!,startDirect=null!,stopDirect=null!,closePair=null!;
    private readonly ScrollViewer confirm=new(){Visibility=Visibility.Collapsed,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private IInputElement? returnTo;
    private bool fromSettings;
    private int searchVersion;
    private string preview="";

    private static CheckBox Toggle(string name)=>new(){Tag="switch",Content=name,Margin=new Thickness(0,4,0,4)};
    private static TextBlock Label(string text,double size=14,string color="Ink")
    {
        var block=new TextBlock{Text=text,FontSize=size,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
        block.SetResourceReference(TextBlock.ForegroundProperty,color);
        return block;
    }
    private static TextBlock Glyph(string symbol,double size=16)
    {
        var glyph=Label(symbol,size,"Secondary");
        glyph.SetResourceReference(TextBlock.FontFamilyProperty,"SymbolFont");
        glyph.TextWrapping=TextWrapping.NoWrap;
        glyph.IsHitTestVisible=false;
        return glyph;
    }
    private static TextBlock Heading(string text)=>new(){Text=text,FontSize=16,FontWeight=FontWeights.SemiBold,
        TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    private static TextBlock Hint(string text)
    {
        var hint=Label(text,12,"Secondary");
        hint.Margin=new Thickness(0,4,0,8);
        return hint;
    }
    private Button ButtonFor(string title,Action action,string? tag=null)
    {
        var button=new Button{Content=title,Tag=tag,MinHeight=32};
        if(!demo)button.Click+=(_,_)=>action();
        return button;
    }
    private Button Icon(string glyph,string title,Action action)
    {
        var button=ButtonFor(glyph,action,"icon");
        button.SetResourceReference(FontFamilyProperty,"SymbolFont");
        button.Width=32;button.FontSize=16;
        button.ToolTip=title;
        AutomationProperties.SetName(button,title);
        return button;
    }
    private static DockPanel Bar(FrameworkElement left,params FrameworkElement[] actions)
    {
        var bar=new DockPanel();
        foreach(var action in actions.Reverse())
        {
            action.Margin=new Thickness(4,0,0,0);
            DockPanel.SetDock(action,Dock.Right);
            bar.Children.Add(action);
        }
        bar.Children.Add(left);
        return bar;
    }
    private static WrapPanel Row(params FrameworkElement[] items)
    {
        var row=new WrapPanel();
        foreach(var item in items)
        {
            item.Margin=new Thickness(0,4,8,4);
            item.VerticalAlignment=VerticalAlignment.Center;
            row.Children.Add(item);
        }
        return row;
    }
    private string Notice
    {
        set{
            feedbackTimer.Stop();
            status.Text=value;
            status.Visibility=value.Length>0?Visibility.Visible:Visibility.Collapsed;
            if(value.Length>0 && !demo && !disposed)feedbackTimer.Start();
        }
    }
    private void BuildViews()
    {
        BuildHistory();
        BuildSettings();
        Notice="";
        status.Margin=new Thickness(0,4,0,0);
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(summary,AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(fileStatus,AutomationLiveSetting.Polite);
        DockPanel.SetDock(status,Dock.Bottom);
        pages.Children.Add(main);pages.Children.Add(settings);pages.Children.Add(pairing);pages.Children.Add(confirm);
        Content=new DockPanel{Margin=new Thickness(4),Children={status,pages}};
        feedbackTimer.Tick+=(_,_)=>Notice="";
        searchDelay.Tick+=(_,_)=>DisplayHistory();
        PreviewKeyDown+=OnKey;
    }

    private void BuildHistory()
    {
        AutomationProperties.SetName(filter,"搜索文字记录");
        AutomationProperties.SetName(history,"剪贴板历史");
        AutomationProperties.SetHelpText(history,"方向键选择，回车复制，Delete 删除，Shift+F10 打开菜单");
        ScrollViewer.SetHorizontalScrollBarVisibility(history,ScrollBarVisibility.Disabled);
        ScrollViewer.SetCanContentScroll(history,true);
        VirtualizingPanel.SetIsVirtualizing(history,true);
        VirtualizingPanel.SetVirtualizationMode(history,VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(history,ScrollUnit.Pixel);
        history.ItemTemplate=new DataTemplate(typeof(ClipRecord)){VisualTree=new FrameworkElementFactory(typeof(RecordRow))};

        var magnifier=Glyph("\uE721",14);
        magnifier.HorizontalAlignment=HorizontalAlignment.Left;magnifier.Margin=new Thickness(10,0,0,0);
        var placeholder=Label("搜索文字记录",13,"Secondary");
        placeholder.Margin=new Thickness(34,0,0,0);placeholder.IsHitTestVisible=false;
        placeholder.TextWrapping=TextWrapping.NoWrap;
        reset=Icon("\uE711","清除搜索  (Esc)",()=>{filter.Clear();filter.Focus();});
        reset.HorizontalAlignment=HorizontalAlignment.Right;reset.Visibility=Visibility.Collapsed;
        reset.FontSize=12;

        configure=Icon("\uE713","本地记录、配对与同步",()=>ShowSettings(true));
        var bar=Bar(new Grid{Children={filter,magnifier,placeholder,reset}},configure);
        bar.Margin=new Thickness(0,0,0,8);
        DockPanel.SetDock(bar,Dock.Top);
        main.Children.Add(bar);
        copy=ButtonFor("复制",CopySelection,"primary");
        copy.ToolTip="双击记录、按 Enter 或 Ctrl+C 复制";
        more=Icon("\uE712","更多操作",()=>OpenMenu(more));
        summary.TextWrapping=TextWrapping.NoWrap;summary.TextTrimming=TextTrimming.CharacterEllipsis;
        count.Margin=new Thickness(4,0,8,0);
        var footer=Bar(summary,count,copy,more);
        footer.Margin=new Thickness(0,8,0,0);
        DockPanel.SetDock(footer,Dock.Bottom);
        main.Children.Add(footer);

        emptyIcon.HorizontalAlignment=HorizontalAlignment.Center;
        emptyTitle.TextAlignment=emptyHint.TextAlignment=TextAlignment.Center;
        emptyTitle.FontWeight=FontWeights.SemiBold;emptyTitle.Margin=new Thickness(0,8,0,4);
        emptyHint.Margin=new Thickness(4,0,4,0);
        next=ButtonFor("",EmptyAction,"primary");
        next.HorizontalAlignment=HorizontalAlignment.Center;next.Margin=new Thickness(0,12,0,0);
        foreach(var element in new FrameworkElement[]{emptyIcon,emptyTitle,emptyHint,progress,next})empty.Children.Add(element);
        mediaBoard.IsVisibleChanged+=(_,_)=>{if(!mediaBoard.IsVisible){movie?.Close();movie=null;}};
        var tabs=Row(ButtonFor("文字",()=>ShowMedia(false)),ButtonFor("图文与文件",()=>ShowMedia(true)),ButtonFor("同步附件",()=>AttachmentsRequested?.Invoke()));
        DockPanel.SetDock(tabs,Dock.Top);main.Children.Add(tabs);
        var body=new Grid{Children={history,empty,mediaBoard}};
        body.SizeChanged+=(_,e)=>emptyIcon.Visibility=e.NewSize.Height<145?Visibility.Collapsed:Visibility.Visible;
        main.Children.Add(body);

        filter.TextChanged+=(_,_)=>{
            var searching=filter.Text.Length>0;
            reset.Visibility=searching?Visibility.Visible:Visibility.Collapsed;
            placeholder.Visibility=searching?Visibility.Collapsed:Visibility.Visible;
            if(!searching || imported.Length<500){DisplayHistory();return;}
            ++searchVersion;
            searchDelay.Stop();
            history.IsEnabled=copy.IsEnabled=false;
            count.Text="查找中…";
            searchDelay.Start();
        };
        history.SelectionChanged+=(_,_)=>copy.IsEnabled=history.IsEnabled && history.SelectedItem!=null;
        history.MouseDoubleClick+=(_,e)=>{
            if(e.ChangedButton==MouseButton.Left && RowAt(e.OriginalSource) is {} row){
                history.SelectedItem=row;CopySelection();e.Handled=true;
            }
        };
        history.PreviewMouseRightButtonDown+=(_,e)=>{
            if(RowAt(e.OriginalSource) is {} row)history.SelectedItem=row;
        };
        history.ContextMenu=new ContextMenu();
        history.ContextMenuOpening+=(_,e)=>{
            if(e.CursorLeft>=0 && RowAt(e.OriginalSource)==null){e.Handled=true;return;}
            FillMenu(history.ContextMenu);
        };
    }
    private ClipRecord? RowAt(object source)=>source is DependencyObject obj &&
        ItemsControl.ContainerFromElement(history,obj) is ListBoxItem {Content:ClipRecord item}?item:null;

    private sealed class RecordRow:DockPanel
    {
        private readonly TextBlock glyph=Glyph("\uE8D2");
        private readonly TextBlock sample=Label("");
        private readonly TextBlock detail=Label("",12,"Secondary");
        public RecordRow()
        {
            MinHeight=42;
            VerticalAlignment=VerticalAlignment.Center;
            glyph.Margin=new Thickness(0,0,12,0);
            if(SystemParameters.HighContrast){
                sample.ClearValue(TextBlock.ForegroundProperty);
                detail.ClearValue(TextBlock.ForegroundProperty);
                glyph.ClearValue(TextBlock.ForegroundProperty);
            }
            sample.TextWrapping=TextWrapping.NoWrap;sample.TextTrimming=TextTrimming.CharacterEllipsis;
            detail.TextWrapping=TextWrapping.NoWrap;detail.TextTrimming=TextTrimming.CharacterEllipsis;
            detail.Margin=new Thickness(0,2,0,0);
            Children.Add(glyph);
            Children.Add(new StackPanel{Children={sample,detail}});
            DataContextChanged+=(_,e)=>{
                if(e.NewValue is not ClipRecord row){sample.Text=detail.Text="";return;}
                glyph.Text=row.Pinned?"\uE840":"\uE8D2";
                if(!SystemParameters.HighContrast)glyph.SetResourceReference(TextBlock.ForegroundProperty,row.Pinned?"Accent":"Secondary");
                var clip=row.Clip;
                var time=clip.Stamp==0?DateTime.Now:DateTimeOffset.FromUnixTimeMilliseconds(clip.Stamp).LocalDateTime;
                string when=clip.Stamp==0?"时间未知":time.Date==DateTime.Today?time.ToString("HH:mm"):
                    time.ToString(time.Year==DateTime.Today.Year?"MM/dd HH:mm":"yyyy/MM/dd HH:mm");
                var text=clip.Text.AsSpan().TrimStart();
                int length=Math.Min(200,text.Length);
                if(length>0 && char.IsHighSurrogate(text[length-1]))length--;
                sample.Text=text[..length].ToString().Replace('\r',' ').Replace('\n',' ').Replace('\t',' ');
                detail.Text=(row.Pinned?"置顶  ·  ":"")+"文字  ·  "+when+(row.Imported?"  ·  已导入":"");
                AutomationProperties.SetName(this,sample.Text+"，"+detail.Text);
            };
        }
    }

    internal static ClipRecord[] FilterRows(ClipRecord[] recent,ClipRecord[] older,string query) =>
        older.Where(x=>x.Pinned).Concat(recent).Concat(older.Where(x=>!x.Pinned))
            .DistinctBy(x=>x.Clip.Hash)
            .Where(x=>query.Length==0 || x.Clip.Text.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();

    private async void DisplayHistory()
    {
        if(disposed)return;
        searchDelay.Stop();
        int version=++searchVersion;
        var query=filter.Text;
        var recent=entries.ToArray();
        var older=imported;
        bool background=older.Length>=500 && query.Length>0;
        if(background){history.IsEnabled=copy.IsEnabled=false;count.Text="查找中…";}
        var rows=background?await System.Threading.Tasks.Task.Run(()=>FilterRows(recent,older,query)):FilterRows(recent,older,query);
        if(disposed || version!=searchVersion)return;
        var chosen=history.SelectedItem as ClipRecord;
        int index=history.SelectedIndex;
        history.ItemsSource=rows;
        history.IsEnabled=true;
        int retained=chosen==null?-1:Array.IndexOf(rows,chosen);
        history.SelectedIndex=rows.Length==0?-1:retained>=0?retained:Math.Clamp(index,0,rows.Length-1);
        copy.IsEnabled=history.SelectedIndex>=0;
        UpdateConnection();
    }

    private void EmptyAction()
    {
        if(filter.Text.Length>0){filter.Clear();filter.Focus();}
        else if(historyError)_=LoadHistory();
        else if(cfg.Active || startupFailed)ShowSettings(true);
        else SetLocalHistory(true);
    }
    private void UpdateEmpty()
    {
        bool searching=filter.Text.Length>0;
        int total=history.Items.Count;
        bool any=total>0;
        empty.Visibility=any?Visibility.Collapsed:Visibility.Visible;
        history.Visibility=copy.Visibility=any?Visibility.Visible:Visibility.Collapsed;
        if(history.IsEnabled)count.Text=any?(searching?$"匹配 {total} 条":$"{total} 条"):"";
        count.ToolTip=$"本次 {entries.Count} 条，已导入 {imported.Length} 条。相同文字合并显示。";
        if(any)return;
        var state=searching?("\uE721","没有匹配的文字","换个关键词试试。","清除搜索"):
            loading?("\uE895","正在读取历史","正在本机加载已导入的文字。",""):
            historyError?("\uEA39","无法读取历史","原文件已保留。请检查访问权限后重试。","重新读取"):
            startupFailed?("\uEA39","记录已暂停","请检查剪贴板设置后重试。","检查设置"):
            listener!=null?("\uE77F","暂无文字记录",cfg.Active && !cfg.Send && !localHistory?
                "收到设备发来的文字后会显示在这里。":"复制一段文字试试，退出助手后清除。",""):
            ("\uE77F","暂无文字记录","仅在本次运行中保留最近 50 条文字。","开启本次记录");
        emptyIcon.Text=state.Item1;emptyTitle.Text=state.Item2;emptyHint.Text=state.Item3;next.Content=state.Item4;
        emptyIcon.SetResourceReference(TextBlock.ForegroundProperty,historyError||startupFailed?"Danger":"Secondary");
        next.Visibility=state.Item4.Length>0?Visibility.Visible:Visibility.Collapsed;
        progress.Visibility=loading && !searching?Visibility.Visible:Visibility.Collapsed;
    }

    private void FillMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        void Add(string name,Action action,string key="",bool danger=false)
        {
            var item=new MenuItem{Header=name,InputGestureText=key,Tag=danger?"danger":null};
            if(!demo)item.Click+=(_,_)=>action();
            menu.Items.Add(item);
        }
        if(history.IsEnabled && history.SelectedItem is ClipRecord selected){
            Add("复制文字",CopySelection,"Ctrl+C");
            Add(selected.Imported?"删除此导入记录…":"删除此会话记录…",DeleteSelected,"Del",true);
            menu.Items.Add(new Separator());
        }
        if(entries.Count>0)Add("清空本次记录…",ClearHistory,"",true);
        if(historyError)Add("重新读取导入历史",()=>_=LoadHistory());
        if(listener!=null || archiveSession!=null)Add("暂停全部",Pause);
        Add("配对与同步",()=>ShowSettings(true));
    }
    private void OpenMenu(Button button)
    {
        var menu=new ContextMenu{PlacementTarget=button,Placement=PlacementMode.Bottom};
        FillMenu(menu);menu.IsOpen=true;
    }

    private void OnKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){
            if(confirm.IsVisible)Dismiss();
            else if(pairing.IsVisible)CancelOffer();
            else if(settings.IsVisible)ShowSettings(false);
            else if(filter.Text.Length>0)filter.Clear();
            else return;
        }
        else if(!main.IsVisible)return;
        else if(e.Key==Key.F && e.KeyboardDevice.Modifiers==ModifierKeys.Control){filter.Focus();filter.SelectAll();}
        else if(!history.IsEnabled)return;
        else if(filter.IsKeyboardFocused && e.Key is Key.Down or Key.Up && history.Items.Count>0){
            int index=e.Key==Key.Down ? 0 : history.Items.Count-1;
            history.SelectedIndex=index;
            history.ScrollIntoView(history.SelectedItem);
            history.UpdateLayout();
            (history.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
        }
        else if(history.IsKeyboardFocusWithin && (e.Key==Key.Enter || e.Key==Key.C && e.KeyboardDevice.Modifiers==ModifierKeys.Control))CopySelection();
        else if(history.IsKeyboardFocusWithin && e.Key==Key.Delete && e.KeyboardDevice.Modifiers==ModifierKeys.None)DeleteSelected();
        else if(filter.IsKeyboardFocused && e.Key==Key.Enter && history.SelectedIndex>=0)CopySelection();
        else return;
        e.Handled=true;
    }

    private void BuildSettings()
    {
        var back=Icon("\uE72B","返回文字历史  (Esc)",()=>ShowSettings(false));
        var title=new StackPanel{Orientation=Orientation.Horizontal,Children={back,Heading("记录与同步")}};
        pause=ButtonFor("暂停全部",Pause,"text");
        var header=Bar(title,pause,ButtonFor("应用",Apply,"primary"));
        header.Margin=new Thickness(0,0,0,8);
        DockPanel.SetDock(header,Dock.Top);
        settings.Children.Add(header);
        var panel=new StackPanel{Margin=new Thickness(0,0,4,0)};
        void Section(string name,params FrameworkElement[] controls)
        {
            var block=new StackPanel();
            foreach(var child in controls)block.Children.Add(child);
            panel.Children.Add(new Expander{Header=name,Content=block,Margin=new Thickness(0,4,0,4)});
        }
        local.Click+=(_,_)=>SetLocalHistory(local.IsChecked==true);
        panel.Children.Add(local);
        panel.Children.Add(Hint("仅保留最近 50 条，关闭后不影响已有同步。"));
        panel.Children.Add(Heading("跨设备文字"));
        panel.Children.Add(lan);
        panel.Children.Add(lanState);
        AutomationProperties.SetName(network,"本机局域网地址");
        AutomationProperties.SetName(paired,"已配对的文字设备");
        AutomationProperties.SetName(code,"WebDAV 网盘同步码");
        revoke=ButtonFor("撤销",ConfirmRevoke,"danger");
        var addressHint=Hint("暂无局域网地址");
        addressHint.IsHitTestVisible=false;
        addressHint.Margin=new Thickness(12,0,28,0);
        network.SelectionChanged+=(_,_)=>addressHint.Visibility=network.SelectedItem==null?Visibility.Visible:Visibility.Collapsed;
        panel.Children.Add(Bar(new Grid{Children={network,addressHint}},Icon("\uE72C","刷新局域网地址",RefreshNetworks)));
        Section("局域网配对",Hint("应用局域网设置后，使用手机的剪贴板同步功能扫码。"),
            ButtonFor("显示配对码",ShowOffer),Hint("已授权的文字设备"),Bar(paired,revoke));
        panel.Children.Add(dav);
        panel.Children.Add(davState);
        Section("WebDAV 同步组",Hint("在资料库配置 WebDAV。首次留空会新建组，也可粘贴已有同步码。"),
            Label("网盘同步码",13),code,Row(ButtonFor("显示同步码",ShowGroup),
            ButtonFor("退出同步组",()=>Confirm("退出同步组？","移除本机组密钥，不会删除网盘密文或撤销其他设备。","退出",LeaveGroup),"danger")));
        send.Margin=receive.Margin=new Thickness(0,4,0,4);
        panel.Children.Add(send);
        panel.Children.Add(receive);
        panel.Children.Add(Hint("应用后仅同步新复制的文字，每条最多 64 KiB。复制敏感信息前请暂停全部。"));

        startDirect=ButtonFor("本次启用直传",StartArchive);
        stopDirect=ButtonFor("停止直传",()=>{StopArchive();if(cfg.AutoArchive)Save(cfg with{AutoArchive=false});});
        Section("附件直传与授权",fileStatus,
            Hint("使用上方局域网地址。与文字分开配对，仅限同一百度账号。启用后可接收手机存档及过期标记。"),
            Row(startDirect,stopDirect,ButtonFor("打开附件",()=>AttachmentsRequested?.Invoke())),
            Row(ButtonFor("生成手机配对文件",CreateArchivePair),
            ButtonFor("忘记附件配对",()=>Confirm("忘记附件配对？","停止直传并移除本机的所有附件配对。文字配对和已有附件将保留。","忘记",ForgetArchive),"danger")));
        settings.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false});
        connection.TextAlignment=TextAlignment.Center;
        connection.Margin=new Thickness(0,4,0,4);
        AutomationProperties.SetLiveSetting(connection,AutomationLiveSetting.Assertive);
        closePair=ButtonFor("关闭配对码",CancelOffer);
        var operations=Row(approve,closePair);
        operations.HorizontalAlignment=HorizontalAlignment.Center;
        pairing.Content=new StackPanel{Children={qr,connection,operations}};
    }
    private void ConfirmRevoke()
    {
        int i=paired.SelectedIndex;
        if(i<0 || i>=cfg.Devices.Length)return;
        var id=cfg.Devices[i].Device;
        Confirm("撤销所选设备？","此设备将不能再收发局域网文字。附件配对不受影响。","撤销",()=>{
            if(!cfg.Devices.Any(x=>x.Device==id))return;
            Save(cfg with {Devices=cfg.Devices.Where(x=>x.Device!=id).ToArray()});
        });
    }
    private void Confirm(string title,string message,string verb,Action accept)
    {
        if(demo || confirm.IsVisible)return;
        returnTo=Keyboard.FocusedElement;
        fromSettings=settings.IsVisible;
        var cancel=ButtonFor("取消",Dismiss);
        var action=ButtonFor(verb,()=>{Dismiss();accept();},"danger");
        var actions=Row(cancel,action);
        actions.HorizontalAlignment=HorizontalAlignment.Right;
        confirm.Content=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8),
            Children={Heading(title),Hint(message),actions}};
        main.Visibility=settings.Visibility=Visibility.Collapsed;
        confirm.Visibility=Visibility.Visible;
        cancel.Focus();
    }
    private void Dismiss()
    {
        if(confirm.Visibility!=Visibility.Visible)return;
        confirm.Visibility=Visibility.Collapsed;confirm.Content=null;
        (fromSettings?settings:main).Visibility=Visibility.Visible;
        if(IsVisible && returnTo is UIElement {IsVisible:true} target)target.Focus();
        returnTo=null;
    }
    private void ShowSettings(bool open)
    {
        CancelOffer();
        Notice="";
        if(!open)code.Clear();
        settings.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        main.Visibility=open?Visibility.Collapsed:Visibility.Visible;
        if(demo)return;
        if(!SystemParameters.HighContrast && SystemParameters.ClientAreaAnimation){
            var duration=TryFindResource("PanelTime") is Duration time?time:new Duration(TimeSpan.FromMilliseconds(150));
            (open?settings:main).BeginAnimation(OpacityProperty,new DoubleAnimation(0.85,1,duration){FillBehavior=FillBehavior.Stop});
        }
        if(open)local.Focus();else configure.Focus();
    }

    private void UpdateConnection()
    {
        int online=service?.RecentlyConnected??0;
        var direct=archive?.OnlineCount??0;
        bool failed=lanFailed || service?.PushFailed==true || cloud?.Retrying==true || archiveFailed || startupFailed;
        bool busy=cloud?.Sending==true || service?.Sending==true;
        string lanText=lanFailed?"局域网连接异常，正在重试":service?.PushFailed==true?"推送失败，请检查设备连接":
            !cfg.Enabled?"局域网已关闭":service==null?"局域网连接中":cfg.Devices.Length==0?"局域网待配对":
            online>0?$"最近连接 {online} 台  ·  已配对 {cfg.Devices.Length} 台":$"已配对 {cfg.Devices.Length} 台  ·  暂无连接";
        string davText=cloud?.Retrying==true?"WebDAV 连接异常，正在重试":cloud==null?"WebDAV 已关闭":
            cloud.Connected?"WebDAV 已连接":"WebDAV 连接中";
        string files=archiveSession==null?(archiveFailed?"附件连接异常":"附件直传已关闭"):
            archive==null?"附件连接中":$"附件已连接 {direct}/{archive.PeerCount} 台";
        if(archive!=null && (fileStatus.Text.StartsWith("已连接 ",StringComparison.Ordinal) ||
            fileStatus.Text.StartsWith("附件已连接 ",StringComparison.Ordinal)))
            fileStatus.Text=files;
        string title=failed?"同步异常":busy?"正在同步…":online>0?$"近期连接 {online} 台":direct>0?$"附件连接 {direct} 台":
            cloud?.Connected==true?"WebDAV 已连接":cfg.Enabled && service!=null?
                (cfg.Devices.Length==0?"等待配对":"设备未连接"):cfg.Active?"正在连接…":
            archiveSession!=null?"等待附件连接":localHistory?"本机记录中":"同步已关闭";
        if(demo && preview=="data"){title="近期连接 2 台";online=2;}
        if(demo && preview=="error"){title="同步异常";failed=true;}
        lanState.Text=lanText;davState.Text=davText;
        summary.Text=title;
        summary.ToolTip=$"{lanText}\n{davText}\n{files}\n本次独立记录{(localHistory?"已开启":"已关闭")}";
        summary.SetResourceReference(TextBlock.ForegroundProperty,failed?"Danger":busy?"Info":
            online+direct>0 || cloud?.Connected==true?"Success":"Secondary");
        pause.Visibility=listener!=null || archiveSession!=null || cfg.Active?Visibility.Visible:Visibility.Collapsed;
        startDirect.Visibility=archiveSession==null?Visibility.Visible:Visibility.Collapsed;
        stopDirect.Visibility=archiveSession==null?Visibility.Collapsed:Visibility.Visible;
        UpdateEmpty();
    }

    internal void PreviewState(string state)
    {
        if(!demo)throw new InvalidOperationException();
        preview=state;
        entries.Clear();imported=[];
        filter.Clear();loading=state=="loading";historyError=state=="error";
        if(state=="data"){
            var now=ClipText.Now;
            imported=[new(ClipText.Create("报价单已更新，请查收。",now-7200000)!,true,true)];
            foreach(var text in new[]{"明天下午三点，产品评审会","Thank you for your feedback.","样品预计周五寄出","第一批订单已确认。"})
                entries.Add(new(ClipText.Create(text,now-60000*(1+entries.Count))!));
        }
        network.ItemsSource=new[]{"选择本机局域网地址"};network.SelectedIndex=0;
        Populate();
        ShowSettings(state=="settings");
        DisplayHistory();
    }
}
