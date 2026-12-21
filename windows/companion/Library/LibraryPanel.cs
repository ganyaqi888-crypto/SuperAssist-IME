using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SuperAssist;

public sealed partial class LibraryPanel : System.Windows.Controls.UserControl, IDisposable
{
    private readonly bool demo;
    private readonly LibraryStore[] stores;
    private readonly CancellationTokenSource shutdown = new();
    private readonly DispatcherTimer poll = new(){Interval=TimeSpan.FromSeconds(60)};
    private CancellationTokenSource? transfer;
    private readonly Grid work = new();
    private readonly DockPanel home=new();
    private readonly DockPanel editor=new(){Visibility=Visibility.Collapsed};
    private readonly Border editorFrame=new(){Background=SystemColors.WindowBrush};
    private readonly DockPanel syncSettings=new(){Visibility=Visibility.Collapsed};
    private readonly DockPanel document=new(){Visibility=Visibility.Collapsed};
    private readonly TextBox search=new(){ToolTip="搜索标题、正文或文件名  (Ctrl+F)"};
    private readonly ComboBox channel=new(){ItemsSource=new[]{"常用资料库","附件剪贴板"},SelectedIndex=0};
    private readonly ComboBox filter=new(){ItemsSource=new[]{"全部类型","话术","图片","视频","文件"},SelectedIndex=0};
    private readonly ComboBox group=new();
    private readonly ListBox items=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    private readonly TextBox preview=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalContentAlignment=VerticalAlignment.Top,Visibility=Visibility.Collapsed,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly TextBox title=new(){MaxLength=200};
    private readonly TextBox text=new(){AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalContentAlignment=VerticalAlignment.Top,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxLength=32000};
    private readonly ComboBox editGroup=new(){MaxWidth=220,MinWidth=120};
    private readonly ComboBox groupKind=new(){ItemsSource=new[]{"话术","图片","视频","文件"},SelectedIndex=0,MinWidth=100};
    private readonly TextBlock section=Label("");
    private readonly TextBlock titleLabel=Label("标题");
    private readonly TextBlock categoryLabel=Label("分类");
    private readonly TextBlock bodyLabel=Label("话术正文");
    private readonly TextBlock syncScope=Label("");
    private readonly TextBlock connection=Label("");
    private readonly TextBlock info=Label("");
    private readonly TextBlock status=Label("");
    private readonly TextBlock emptyTitle=Label("");
    private readonly TextBlock emptyHint=Label("");
    private readonly StackPanel empty=new(){VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,8,4)};
    private readonly WrapPanel actions=new(){Visibility=Visibility.Collapsed};
    private readonly TextBox page=new(){Text="1",Width=64,MaxLength=6,Padding=new Thickness(5,3,5,3)};
    private readonly Button cancel,syncNow,newText,reset,importFiles,copy,previewButton,save,saveAs;
    private readonly MenuItem newGroup,sendLan,favorite;
    private readonly WrapPanel pdfActions;
    private bool creatingGroup;
    private readonly TextBox url=new(){MinWidth=200};
    private readonly TextBox user=new(){MinWidth=95};
    private readonly TextBox folder=new(){MinWidth=92,ToolTip="留空沿用手机默认同步目录"};
    private readonly PasswordBox password=new(){MinWidth=90};
    private readonly CheckBox remember=new(){Content="本机记住（Windows 用户加密）"};
    private readonly CheckBox auto=new(){Content="本次会话每分钟同步"};
    private readonly string?[] scheduled=new string?[2];
    private LibraryItem[] heads=[];
    private bool busy,updating,disposed;
    private int mode=>channel.SelectedIndex==1?1:0;
    private LibraryStore store=>stores[mode];
    private string Category=>group.SelectedItem is LibraryItem g?g.Id:"";
    private LibraryItem Selected=>items.SelectedItem as LibraryItem??throw new InvalidDataException("请先选择一项。");
    private static string TypeFor(int index)=>index switch {2=>"image",3=>"video",4=>"file",_=>"text"};

    public LibraryPanel() : this(false) { }

    internal LibraryPanel(bool demo)
    {
        this.demo=demo;
        stores=demo ? [] : [
            new(Path.Combine(DavAccount.Home,"main"),false),
            new(Path.Combine(DavAccount.Home,"attachments"),true)];
        cancel=Button("停止传输",()=>transfer?.Cancel());
        cancel.Visibility=Visibility.Collapsed;
        syncNow=Button("立即同步",()=>Sync(mode,true));
        newText=Button("新话术",()=>OpenEditor(false));
        newGroup=MenuAction("新建分类",()=>OpenEditor(false,true));
        reset=Button("清除筛选",ResetFilters);
        importFiles=Button("导入文件",PickFiles,true);
        copy=Button("复制",Copy,true);
        previewButton=Button("预览",Preview);
        sendLan=MenuAction("局域网发送",SendLan);
        favorite=MenuAction("收藏到资料库",Favorite);
        pdfActions=Row(Label("页码"),page,Button("复制单页图片",Pdf));
        save=Button("保存话术",SaveEditor,true);
        saveAs=Button("另存为新话术",AddText);
        BuildHome();
        BuildEditor();
        BuildSync();
        BuildPreview();

        status.Margin=new Thickness(0,6,0,0);
        status.Style=new Style(typeof(TextBlock)){Triggers={
            new Trigger{Property=TextBlock.TextProperty,Value="",Setters={new Setter(VisibilityProperty,Visibility.Collapsed)}}}};
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        status.Foreground=Muted;status.FontSize=12;
        var bottom=new DockPanel();
        DockPanel.SetDock(cancel,Dock.Right);
        bottom.Children.Add(cancel);bottom.Children.Add(status);
        DockPanel.SetDock(bottom,Dock.Bottom);
        Content=new DockPanel{Children={bottom,work}};
        if(demo){IsHitTestVisible=false;Groups();UpdateConnection();return;}

        IsVisibleChanged+=(_,_)=>{
            if(IsVisible)return;
            HidePreview();
            if(document.Visibility==Visibility.Visible)ShowPage(home);
        };
        items.MouseDoubleClick+=(_,e)=>{
            if(e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(items,source) is ListBoxItem)
                TryAction(Copy);
        };
        KeyDown+=OnKey;
        channel.SelectionChanged+=(_,_)=>{
            New();heads=[];ResetFilters();Groups();
            auto.IsChecked=scheduled[mode]!=null;
            UpdateConnection();Reload();
        };
        filter.SelectionChanged+=(_,_)=>Groups();
        group.SelectionChanged+=(_,_)=>{if(!updating)ShowRows();};
        search.TextChanged+=(_,_)=>ShowRows();
        items.SelectionChanged+=(_,_)=>SelectItem();
        auto.Click+=(_,_)=>{
            if(auto.IsChecked==true){
                if(Binding() is {} identity&&ConfirmTransfer()) { scheduled[mode]=identity; Sync(mode,false); }
                else{auto.IsChecked=false;status.Text="请先配置连接，并确认同步范围。";}
            }
            else scheduled[mode]=null;
            SaveSchedules();
            UpdateConnection();
        };
        DavAccount.Changed+=AccountChanged;
        poll.Tick+=(_,_)=>{
            if(habits!=null&&habitTask==null)SyncHabits();
            if(busy||scheduled.All(x=>x==null)||editor.IsVisible)return;
            var identity=Binding();
            if(identity==null||!scheduled.Contains(identity))return;
            _=Run(async ct=>{
                for(int i=0;i<stores.Length;i++)
                    if(scheduled[i]==identity)
                        await SyncAndDownload(stores[i],ct);
            },true);
        };
        LanAttachments.ReceiveFileAsync=ReceiveLan;
        LanAttachments.ExpireAsync=ExpireLan;
        ShowAccount();RestoreAccount();Reload();
        poll.Start();
    }

    private static Brush Muted=>SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(89,96,107));
    private static TextBlock Label(string value)=>new(){Text=value,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
    private static WrapPanel Row(params FrameworkElement[] controls)
    {
        var row=new WrapPanel();
        foreach(var c in controls){c.Margin=new Thickness(0,4,8,4);c.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(c);}
        return row;
    }
    private static DockPanel Bar(FrameworkElement left,params Button[] actions)
    {
        var row=new DockPanel();
        foreach(var action in actions.Reverse())
        {
            action.Margin=new Thickness(8,0,0,0);
            DockPanel.SetDock(action,Dock.Right);
            row.Children.Add(action);
        }
        row.Children.Add(left);
        return row;
    }
    private static void DockTo(DockPanel parent,FrameworkElement child,Dock side)
    {
        DockPanel.SetDock(child,side);
        parent.Children.Add(child);
    }
    private Button Button(string label,Action action,bool primary=false)
    {
        var button=new Button{Content=label,Padding=new Thickness(8,4,8,4),MinHeight=30,Tag=primary?"primary":null};
        if(!demo)button.Click+=(_,_)=>TryAction(action);
        return button;
    }
    private MenuItem MenuAction(string label,Action action)
    {
        var entry=new MenuItem{Header=label};
        if(!demo)entry.Click+=(_,_)=>{if(!busy&&home.IsEnabled&&home.IsVisible)TryAction(action);};
        return entry;
    }
    private Button MoreActions()
    {
        var menu=new ContextMenu{Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
        menu.Items.Add(MenuAction("从剪贴板导入",Paste));
        menu.Items.Add(newGroup);
        var separator=new Separator();
        foreach(var item in new FrameworkElement[]{separator,MenuAction("另存文件",Export),favorite,sendLan,MenuAction("删除",Delete)})
        {
            if(item!=favorite&&item!=sendLan)item.SetBinding(VisibilityProperty,new Binding(nameof(Visibility)){Source=actions});
            menu.Items.Add(item);
        }
        var more=new Button{Content="更多",MinHeight=30,Padding=new Thickness(8,4,8,4),ContextMenu=menu};
        more.ToolTip="从剪贴板导入、新建分类及所选资料操作";
        menu.PlacementTarget=more;
        more.Click+=(_,_)=>menu.IsOpen=true;
        return more;
    }
    private void TryAction(Action action)
    {
        if(demo||disposed)return;
        try{action();}catch(Exception e){Error(e);}
    }
    private void BuildHome()
    {
        work.Children.Add(home);
        AutomationProperties.SetName(search,"搜索标题、正文或文件名");
        AutomationProperties.SetName(channel,"资料范围");
        AutomationProperties.SetName(filter,"资料类型");
        AutomationProperties.SetName(group,"资料分类");
        AutomationProperties.SetName(items,"资料列表");
        AutomationProperties.SetName(page,"PDF 页码");
        AutomationProperties.SetLiveSetting(connection,AutomationLiveSetting.Polite);
        search.Padding=new Thickness(32,6,9,6);
        var icon=new TextBlock{Text="\uE721",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=14,Foreground=Muted,
            VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(11,0,0,0),IsHitTestVisible=false};
        var hint=new TextBlock{Text="搜索资料",Foreground=Muted,Margin=new Thickness(34,0,6,0),
            TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
        search.TextChanged+=(_,_)=>hint.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        var top=Bar(new Grid{Children={search,icon,hint}},newText,importFiles,MoreActions());
        top.Margin=new Thickness(0,0,0,7);
        DockTo(home,top,Dock.Top);
        var filters=new Grid{Margin=new Thickness(0,0,0,8)};
        foreach(var picker in new[]{channel,filter,group})
        {
            picker.Padding=new Thickness(7,4,6,4);
            picker.Margin=new Thickness(0,0,picker==group?0:7,0);
            Grid.SetColumn(picker,filters.ColumnDefinitions.Count);
            filters.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(picker==filter?0.88:1,GridUnitType.Star)});
            filters.Children.Add(picker);
        }
        DockTo(home,filters,Dock.Top);
        connection.FontSize=12;connection.Foreground=Muted;
        var footer=Bar(connection,syncNow,Button("同步设置",()=>ShowPage(syncSettings)));
        footer.Margin=new Thickness(0,8,0,0);
        DockTo(home,footer,Dock.Bottom);
        actions.Margin=new Thickness(0,6,0,0);
        foreach(var action in new[]{copy,previewButton,Button("编辑",()=>OpenEditor(true))})
        {
            action.Margin=new Thickness(0,0,7,0);
            action.VerticalAlignment=VerticalAlignment.Center;
            actions.Children.Add(action);
        }
        actions.Children.Add(pdfActions);
        DockTo(home,actions,Dock.Bottom);

        var list=new DockPanel();
        info.FontSize=13;info.FontWeight=FontWeights.SemiBold;
        info.TextWrapping=TextWrapping.NoWrap;
        info.TextTrimming=TextTrimming.CharacterEllipsis;
        reset.FontSize=12;reset.MinHeight=26;reset.Padding=new Thickness(7,2,7,2);
        var header=Bar(info,reset);
        header.Margin=new Thickness(10,4,5,0);header.MinHeight=26;
        DockTo(list,header,Dock.Top);
        ScrollViewer.SetHorizontalScrollBarVisibility(items,ScrollBarVisibility.Disabled);
        items.ItemTemplate=new DataTemplate{VisualTree=new FrameworkElementFactory(typeof(RecordRow))};
        var accent=SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(0,113,227));
        var tint=SystemParameters.HighContrast?SystemColors.WindowBrush:new SolidColorBrush(Color.FromRgb(224,237,253));
        var paper=SystemColors.WindowBrush;
        var art=new Grid{Width=76,Height=62,IsHitTestVisible=false};
        void Stroke(string path,Brush ink,Brush? fill=null)=>art.Children.Add(new System.Windows.Shapes.Path{
            Data=Geometry.Parse(path),Stroke=ink,Fill=fill,StrokeThickness=1.75,StrokeLineJoin=PenLineJoin.Round,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round});
        Stroke("M9,17 Q9,12 14,12 H28 L35,18 H58 Q63,18 63,23 V47 Q63,52 58,52 H14 Q9,52 9,47 Z",accent,tint);
        Stroke("M19,30 V13 Q19,10 22,10 H51 Q54,10 54,13 V30 Z",accent,paper);
        Stroke("M26,17 H46 M26,22 H40",accent);
        Stroke("M10,49 L16,30 Q17,27 21,27 H65 Q70,27 69,32 L63,50 Q62,54 58,54 H14 Q9,54 10,49 Z",accent,tint);
        var emblem=new Viewbox{Height=38,Child=art};
        empty.Children.Add(emblem);
        emptyTitle.FontSize=15;emptyTitle.FontWeight=FontWeights.SemiBold;
        emptyTitle.Margin=new Thickness(0,4,0,3);
        emptyTitle.TextAlignment=emptyHint.TextAlignment=TextAlignment.Center;
        emptyHint.FontSize=12;emptyHint.Foreground=Muted;
        empty.Children.Add(emptyTitle);empty.Children.Add(emptyHint);
        var body=new Grid{Children={items,empty}};
        body.SizeChanged+=(_,e)=>emblem.Visibility=e.NewSize.Height<100?Visibility.Collapsed:Visibility.Visible;
        list.Children.Add(body);
        home.Children.Add(new Border{CornerRadius=new CornerRadius(12),Child=list,Padding=new Thickness(2),
            Background=SystemParameters.HighContrast?SystemColors.WindowBrush:new SolidColorBrush(Color.FromRgb(246,247,249)),
            BorderThickness=new Thickness(1),BorderBrush=SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(232,234,238))});
    }
    // Build only visible rows. The list retains the actual revisions for copy, preview and edit.
    private sealed class RecordRow : DockPanel
    {
        public RecordRow()
        {
            var kind=new TextBlock{Width=48,FontSize=12,VerticalAlignment=VerticalAlignment.Center};
            var name=new TextBlock{TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold};
            var detail=new TextBlock{TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12,Margin=new Thickness(0,2,0,0)};
            if(!SystemParameters.HighContrast)kind.Foreground=detail.Foreground=Muted;
            Children.Add(kind);Children.Add(new StackPanel{Children={name,detail}});
            DataContextChanged+=(_,e)=>{
                if(e.NewValue is not LibraryItem x)return;
                kind.Text=IsPdf(x)?"PDF":x.KindName;
                name.Text=SingleLine(x.Title);
                detail.Text=x.Kind=="text"?SingleLine(x.Text):$"{x.Bytes:N0} 字节  ·  {SingleLine(x.Filename)}";
            };
        }
        private static string SingleLine(string value)=>value[..Math.Min(200,value.Length)].Replace('\r',' ').Replace('\n',' ');
    }
    private void BuildEditor()
    {
        editorFrame.Child=editor;
        editorFrame.SetBinding(VisibilityProperty,new Binding(nameof(Visibility)){Source=editor});
        editorFrame.BorderBrush=SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(213,216,222));
        work.Children.Add(editorFrame);
        AutomationProperties.SetName(title,"标题或分类名称");
        AutomationProperties.SetName(text,"话术正文");
        AutomationProperties.SetName(editGroup,"保存到分类");
        AutomationProperties.SetName(groupKind,"新分类的资料类型");
        section.FontWeight=FontWeights.SemiBold;section.FontSize=16;
        DockTo(editor,Bar(section,Button("取消",New),saveAs,save),Dock.Top);
        titleLabel.Margin=new Thickness(0,8,0,3);
        DockTo(editor,titleLabel,Dock.Top);DockTo(editor,title,Dock.Top);
        var options=Row(categoryLabel,editGroup,groupKind);
        options.Margin=new Thickness(0,6,0,0);
        DockTo(editor,options,Dock.Top);
        bodyLabel.Margin=new Thickness(0,3,0,3);
        DockTo(editor,bodyLabel,Dock.Top);
        editor.Children.Add(text);
    }
    private void BuildSync()
    {
        work.Children.Add(syncSettings);
        AutomationProperties.SetName(provider,"同步服务");
        AutomationProperties.SetName(url,"WebDAV HTTPS 地址");
        AutomationProperties.SetName(folder,"WebDAV 目录");
        AutomationProperties.SetName(user,"WebDAV 账号");
        AutomationProperties.SetName(password,"WebDAV 应用密码");
        AutomationProperties.SetName(code,"百度一次性授权码");
        syncScope.FontWeight=FontWeights.SemiBold;
        DockTo(syncSettings,Bar(syncScope,Button("返回列表",()=>ShowPage(home))),Dock.Top);
        var content=new StackPanel{Margin=new Thickness(0,8,0,0)};
        password.MinHeight=code.MinHeight=32;
        password.VerticalContentAlignment=code.VerticalContentAlignment=VerticalAlignment.Center;
        password.Padding=code.Padding=new Thickness(7,4,7,4);
        auto.Tag="switch";
        content.Children.Add(Row(provider,Button("立即同步",()=>Sync(mode,true),true),auto));
        content.Children.Add(Label("同步当前资料库的所有记录。纯文字剪贴板在「配对与同步」单独设置。"));
        var options=new StackPanel();
        options.Children.Add(Row(Label("HTTPS 地址"),url,Label("目录"),folder));
        options.Children.Add(Row(Label("账号"),user,Label("应用密码"),password));
        options.Children.Add(Row(remember,Button("保存连接",SaveAccount),Button("断开并忘记",()=>DavAccount.Save(null,false))));
        options.Children.Add(Label("目录留空沿用手机默认设置。文字同步共用此连接，保存时不会上传。修改连接需重新输入应用密码。"));
        var webdav=new Expander{Header="WebDAV 连接设置",Content=options,IsExpanded=true};
        content.Children.Add(webdav);
        if(!demo)
        {
            var authorization=BaiduOptions();
            content.Children.Add(authorization);
            content.Children.Add(HabitOptions());
            provider.SelectionChanged+=(_,_)=>{
                webdav.IsExpanded=!useBaidu;
                if(authorization is Expander panel)panel.IsExpanded=useBaidu;
                UpdateConnection();
            };
        }
        syncSettings.Children.Add(new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
    }
    private void BuildPreview()
    {
        work.Children.Add(document);
        var bar=Bar(Label("文字预览"),Button("关闭预览",()=>{HidePreview();ShowPage(home);}));
        bar.Margin=new Thickness(0,0,0,8);
        DockTo(document,bar,Dock.Top);
        document.Children.Add(preview);
        var viewer=new ScrollViewer{Content=media,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        viewer.SetBinding(VisibilityProperty,new Binding(nameof(Visibility)){Source=media});
        work.Children.Add(viewer);
        media.IsVisibleChanged+=(_,_)=>{
            if(media.IsVisible)home.Visibility=Visibility.Collapsed;
            else home.Visibility=Visibility.Visible;
        };
    }
    private void ShowPage(DockPanel active)
    {
        foreach(var panel in new[]{home,editor,syncSettings,document})
            panel.Visibility=panel==active?Visibility.Visible:Visibility.Collapsed;
        // Keep the list in view behind the short category and file-title forms.
        bool compact=active==editor && text.Visibility==Visibility.Collapsed;
        if(compact)home.Visibility=Visibility.Visible;
        home.IsEnabled=!compact;
        home.Opacity=compact&&!SystemParameters.HighContrast?0.45:1;
        editorFrame.VerticalAlignment=compact?VerticalAlignment.Center:VerticalAlignment.Stretch;
        editorFrame.MaxWidth=compact?440:double.PositiveInfinity;
        editorFrame.CornerRadius=new CornerRadius(compact?12:0);
        editorFrame.BorderThickness=new Thickness(compact?1:0);
        editorFrame.Padding=new Thickness(compact?16:0);
        if(active==syncSettings)UpdateConnection();
        if(!demo && !SystemParameters.HighContrast && SystemParameters.ClientAreaAnimation)
            active.BeginAnimation(OpacityProperty,new DoubleAnimation(0.8,1,TimeSpan.FromMilliseconds(120)){FillBehavior=FillBehavior.Stop});
    }
    private void UpdateConnection()
    {
        bool ready=!demo && Binding()!=null;
        var state=ready?(useBaidu?"百度网盘已授权":"WebDAV 已配置"):"仅本地使用";
        if(scheduled[mode]!=null)state+=" · 每分钟同步";
        connection.Text=state;
        syncScope.Text=channel.SelectedItem+"  ·  "+state;
        syncNow.Visibility=ready?Visibility.Visible:Visibility.Collapsed;
    }
    private void OnKey(object sender,KeyEventArgs e)
    {
        if(busy||demo)return;
        if(e.Key==Key.Escape)
        {
            if(media.IsVisible||document.IsVisible){HidePreview();ShowPage(home);}
            else if(editor.IsVisible)New();
            else if(syncSettings.IsVisible)ShowPage(home);
            else if(search.Text.Length>0)search.Clear();
            else return;
        }
        else if(editor.IsVisible && e.Key==Key.S && Keyboard.Modifiers==ModifierKeys.Control)TryAction(SaveEditor);
        else if(!home.IsVisible||!home.IsEnabled)return;
        else if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control){search.Focus();search.SelectAll();}
        else if(e.Key==Key.N && Keyboard.Modifiers==ModifierKeys.Control && mode==0)OpenEditor(false);
        else if(search.IsKeyboardFocused && e.Key==Key.Down && items.Items.Count>0)
        {
            if(items.SelectedIndex<0)items.SelectedIndex=0;
            items.ScrollIntoView(items.SelectedItem);items.UpdateLayout();
            (items.ItemContainerGenerator.ContainerFromItem(items.SelectedItem) as ListBoxItem)?.Focus();
        }
        else if(items.IsKeyboardFocusWithin && (e.Key==Key.Enter || e.Key==Key.C && Keyboard.Modifiers==ModifierKeys.Control))
            TryAction(Copy);
        else return;
        e.Handled=true;
    }
    private void Error(Exception e)=>status.Text=e switch{
        InvalidDataException => e.Message,
        HttpRequestException h when h.StatusCode!=null => "网盘返回 HTTP "+(int)h.StatusCode+"，请检查账号、路径和访问权限。",
        HttpRequestException => "无法连接网盘，请检查网络和 HTTPS 地址。",
        OperationCanceledException => "传输已停止或超时。可重新同步。",
        _ => "操作未完成，请检查文件、格式、可用空间和权限。"
    };
    private async Task Run(Func<CancellationToken,Task> job,bool refresh=false,Action? complete=null,bool quiet=false)
    {
        if(busy||disposed)return;
        busy=true;
        work.IsEnabled=false;
        cancel.Visibility=quiet?Visibility.Collapsed:Visibility.Visible;
        if(!quiet)status.Text="处理中…";
        using var token=CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        transfer=token;
        try
        {
            await writes.WaitAsync(token.Token);
            try{await Task.Run(()=>job(token.Token),token.Token);}
            finally{writes.Release();}
            token.Token.ThrowIfCancellationRequested();
            if(!quiet)status.Text="已完成";
            complete?.Invoke();
        }
        catch(Exception ex){Error(ex);}
        finally{
            transfer=null;
            cancel.Visibility=Visibility.Collapsed;
            work.IsEnabled=true;
            if(!disposed)UpdateConnection();
            busy=false;
            if(!disposed&&queued>=0){int m=queued;queued=-1;if(mode!=m)refresh=false;ShowChannel(m);}
            if(!disposed&&(refresh||mode==1&&Interlocked.Exchange(ref refreshInbox,0)!=0)) Reload();
        }
    }
    private void ShowAccount()
    {
        var saved=DavAccount.Load();
        url.Text=saved?.Url??"";
        user.Text=saved?.User??"";
        password.Clear();
        folder.Text=saved?.Folder is {} f&&f!=DavAccount.DefaultFolder?f:"";
        remember.IsChecked=false;
        UpdateConnection();
    }
    private void SaveAccount()=>DavAccount.Save(DavAccount.Create(url.Text,user.Text,password.Password,string.IsNullOrWhiteSpace(folder.Text)?DavAccount.DefaultFolder:folder.Text),remember.IsChecked==true);
    private void AccountChanged()
    {
        Array.Clear(scheduled);transfer?.Cancel();auto.IsChecked=false;
        ShowAccount();
        status.Text=DavAccount.Load()==null?"已断开 WebDAV 连接。":"已保存 WebDAV 连接。";
    }
    private bool ConfirmTransfer() => Binding()!=null &&
        MessageBox.Show($"将双向同步“{channel.SelectedItem}”内的所有记录和附件，包括本地待传历史版本。请核对目标账号。\n{Destination()}\n首次连接后此库将绑定到该目标。","确认同步",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    private void Sync(int target,bool ask)
    {
        if(Binding()==null){status.Text="请先配置所选网盘。";return;}
        if(ask&&!ConfirmTransfer())return;
        _=Run(ct=>SyncAndDownload(stores[target],ct),true,()=>status.Text="已同步。");
    }
    private void Reload()
    {
        var active=store;
        LibraryItem[] data=[];
        _=Run(_=>{data=active.Read().Heads();return Task.CompletedTask;},false,()=>{heads=data;Groups();},true);
    }
    private void Groups()
    {
        string old=Category;
        updating=true;
        var groups=heads.Where(x=>x.Kind=="category"&&(filter.SelectedIndex==0||x.Scope==TypeFor(filter.SelectedIndex)))
            .DistinctBy(x=>x.Id).ToArray();
        group.ItemsSource=new object[]{"全部分类"}.Concat(groups).ToArray();
        group.SelectedIndex=1+Array.FindIndex(groups,x=>x.Id==old);
        updating=false;ShowRows();
    }
    private void ResetFilters()
    {
        search.Clear();filter.SelectedIndex=0;
        if(group.Items.Count>0)group.SelectedIndex=0;
    }
    private void ShowRows()
    {
        var selected=items.SelectedItem as LibraryItem;
        string query=search.Text.Trim(),cat=Category,kind=TypeFor(filter.SelectedIndex);
        var rows=heads.Where(x=>x.Kind!="category"&&(filter.SelectedIndex==0||kind==x.Kind)&&
           (cat==""||cat==x.Category)&&(query==""||x.Title.Contains(query,StringComparison.OrdinalIgnoreCase)||
            x.Text.Contains(query,StringComparison.OrdinalIgnoreCase)||x.Filename.Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();
        updating=true;
        items.ItemsSource=rows;
        items.SelectedItem=rows.FirstOrDefault(x=>x.Revision==selected?.Revision);
        updating=false;
        bool filtered=query!=""||cat!=""||filter.SelectedIndex!=0;
        newGroup.Visibility=newText.Visibility=mode==0?Visibility.Visible:Visibility.Collapsed;
        reset.Visibility=filtered?Visibility.Visible:Visibility.Collapsed;
        empty.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        items.Visibility=rows.Length==0?Visibility.Collapsed:Visibility.Visible;
        emptyTitle.Text=filtered?"没有匹配的资料":mode==0?"还没有常用资料":"还没有附件";
        emptyHint.Text=filtered?"换个关键词，或清除筛选再试。":mode==0?"导入文件，或新建一条常用话术。":"从剪贴板导入图片、文件，或同步手机上的附件。";
        if(items.SelectedItem==null)
        {
            HidePreview();
            if(document.Visibility==Visibility.Visible)ShowPage(home);
        }
        UpdateSelection();
    }
    private static bool IsPdf(LibraryItem item)=>item.Filename.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase);
    private void SelectItem()
    {
        if(updating)return;
        HidePreview();page.Text="1";
        UpdateSelection();
    }
    private void UpdateSelection()
    {
        var item=items.SelectedItem as LibraryItem;
        importFiles.Tag=item==null?"primary":null;
        actions.Visibility=item!=null?Visibility.Visible:Visibility.Collapsed;
        if(item==null)
        {
            sendLan.Visibility=favorite.Visibility=Visibility.Collapsed;
            info.Text=items.Items.Count==0?(mode==0?"常用资料  ·  0 条":"附件  ·  0 条"):$"共 {items.Items.Count} 条  ·  双击复制";
            info.ToolTip=null;
            return;
        }
        var state=item.Kind=="text"?$"话术  ·  {item.Text.Length} 字":$"{item.Filename}  ·  {item.Bytes:N0} 字节";
        if(heads.Count(x=>x.Id==item.Id)>1)state="存在并行版本  ·  "+state;
        info.Text=state;info.ToolTip=state;
        pdfActions.Visibility=IsPdf(item)?Visibility.Visible:Visibility.Collapsed;
        sendLan.Visibility=item.Hash!=""?Visibility.Visible:Visibility.Collapsed;
        favorite.Visibility=mode==1 && item.Hash!=""?Visibility.Visible:Visibility.Collapsed;
        previewButton.Visibility=item.Kind!="file" || Path.GetExtension(item.Filename).ToLowerInvariant() is
            ".txt" or ".csv" or ".docx" or ".xlsx" or ".pptx" ? Visibility.Visible:Visibility.Collapsed;
    }
    private LibraryItem? editing;
    private void OpenEditor(bool existing,bool category=false)
    {
        creatingGroup=category;
        editing=existing?Selected:null;
        var kind=editing?.Kind??"text";
        title.Text=editing?.Title??"";
        text.Text=editing?.Text??"";
        groupKind.SelectedIndex=Math.Max(0,filter.SelectedIndex-1);
        groupKind.Visibility=category?Visibility.Visible:Visibility.Collapsed;
        editGroup.Visibility=category?Visibility.Collapsed:Visibility.Visible;
        var groups=heads.Where(x=>x.Kind=="category"&&x.Scope==kind).DistinctBy(x=>x.Id).ToArray();
        editGroup.ItemsSource=new object[]{"未分类"}.Concat(groups).ToArray();
        editGroup.SelectedIndex=1+Array.FindIndex(groups,x=>x.Id==(editing?.Category??Category));
        section.Text=category?"新建分类":existing?"编辑"+editing!.KindName:"新话术";
        titleLabel.Text=category?"分类名称（最多 60 字）":"标题";
        categoryLabel.Text=category?"资料类型":"分类";
        text.Visibility=bodyLabel.Visibility=!category && kind=="text"?Visibility.Visible:Visibility.Collapsed;
        saveAs.Visibility=existing && kind=="text" && mode==0?Visibility.Visible:Visibility.Collapsed;
        save.Content=category?"创建分类":existing?"更新所选":"保存话术";
        ShowPage(editor);
        title.Focus();title.SelectAll();
    }
    private void SaveEditor()
    {
        if(string.IsNullOrWhiteSpace(title.Text))throw new InvalidDataException(creatingGroup?"请输入分类名称。":"请输入标题。");
        if(creatingGroup)AddGroup();
        else if(editing!=null)Edit();
        else AddText();
    }
    private void New()
    {
        editing=null;creatingGroup=false;
        items.SelectedItem=null;title.Clear();text.Clear();
        ShowPage(home);
    }
    private string AssignedKind(string kind)=>group.SelectedItem is LibraryItem g&&g.Scope==kind?g.Id:"";
    private string EditedCategory=>editGroup.SelectedItem is LibraryItem g?g.Id:"";
    private void Append(LibraryItem item)
    {
        var active=store;_=Run(_=>{active.Append(item);return Task.CompletedTask;},true,New);
    }
    private void AddGroup()
    {
        if(store.Archive||groupKind.SelectedIndex<0)throw new InvalidDataException("请在常用资料库里先选择话术、图片、视频或文件类型。");
        string kind=TypeFor(groupKind.SelectedIndex+1),name=title.Text.Trim();
        if(name.Length is 0 or >60||name.Any(char.IsControl)||name is "未分组" or "全部分组" or "所有分类" or "未分类" ||
           heads.Any(x=>x.Kind=="category"&&x.Scope==kind&&string.Equals(name,x.Title,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("请输入不同的分类名，最多 60 字。");
        Append(LibraryItem.New("category",name,"",kind=="text"?"":"gallery:"+kind));
    }
    private void AddText()
    {
        if(store.Archive||string.IsNullOrWhiteSpace(text.Text))throw new InvalidDataException("请在常用资料库输入话术正文。");
        if(string.IsNullOrWhiteSpace(title.Text))throw new InvalidDataException("请输入话术标题。");
        Append(LibraryItem.New("text",title.Text,EditedCategory,text.Text));
    }
    private void Edit()
    {
        var x=editing??throw new InvalidDataException("请重新选择资料。");
        if(items.SelectedItem is not LibraryItem current || current.Revision!=x.Revision)
            throw new InvalidDataException("资料已更改，请返回列表重新选择。");
        Append(x.Edit(title.Text,x.Kind=="text"?text.Text:x.Text,EditedCategory));
    }
    private void Delete()
    {
        var x=Selected;
        if(MessageBox.Show("删除所选版本？同步后其他设备也会看到删除。","确认",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)
            Append(x.Edit(x.Title,"",x.Category,true));
    }
    private void PickFiles()
    {
        var dialog=new Microsoft.Win32.OpenFileDialog{Multiselect=true,Title="选择要导入的附件"};
        if(dialog.ShowDialog()==true)Import(dialog.FileNames);
    }
    private void Import(string[] names)
    {
        var active=store;
        var category=group.SelectedItem as LibraryItem;
        _=Run(async ct=>{
            foreach(var file in names)
            {
                ct.ThrowIfCancellationRequested();
                if(!Path.IsPathFullyQualified(file)||file.StartsWith(@"\\",StringComparison.Ordinal)||
                    !File.Exists(file)||(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("请选择本机普通文件。");
                await using var stream=File.OpenRead(file);
                await active.ImportAsync(stream,Path.GetFileName(file),category?.Id??"",ct);
            }
        },true);
    }
    private void Paste()
    {
        if(System.Windows.Clipboard.ContainsFileDropList())
        {
            var files=System.Windows.Clipboard.GetFileDropList().Cast<string>().ToArray();
            if(files.Length!=0&&MessageBox.Show($"从剪贴板导入 {files.Length} 个文件？\n{string.Join("\n",files.Take(4))}","确认导入",MessageBoxButton.YesNo)==MessageBoxResult.Yes)Import(files);
        }
        else if(System.Windows.Clipboard.GetImage() is {} bitmap)
        {
            bitmap.Freeze();var active=store;string cat=AssignedKind("image");
            _=Run(async ct=>{
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var data=new MemoryStream();encoder.Save(data);data.Position=0;
                await active.ImportAsync(data,$"图片-{DateTime.Now:yyyyMMdd-HHmmss}.png",cat,ct);
            },true);
        }
        else if(!store.Archive&&System.Windows.Clipboard.ContainsText())
        {
            var value=System.Windows.Clipboard.GetText();
            if(value.Length>32000)throw new InvalidDataException("话术超过 32000 字。");
            OpenEditor(false);text.Text=value;title.Text=value.Split('\n')[0].Trim()[..Math.Min(40,value.Split('\n')[0].Trim().Length)];
            status.Text="确认标题和正文后点击保存话术。";
        }
        else status.Text="请先复制图片或文件。";
    }
    private async Task<string> Local(LibraryStore active,LibraryItem x,CancellationToken ct)
    {
        if(!await active.ValidAsync(x,ct))
        {
            await Cloud(active).DownloadAsync(x,ct);
        }
        return active.Blob(x);
    }
    private void Favorite()
    {
        var active=store;var item=Selected;
        if(!active.Archive)throw new InvalidDataException("请在附件剪贴板中选择要收藏的文件。");
        _=Run(async ct=>{
            await using var file=File.OpenRead(await Local(active,item,ct));
            await stores[0].ImportAsync(file,item.Filename,"",ct);
        },false,()=>status.Text="已收藏到常用资料库。");
    }
    private void Export()
    {
        var active=store;var item=Selected;
        var save=new Microsoft.Win32.SaveFileDialog{FileName=item.Kind=="text"?"话术.txt":item.SafeName(),OverwritePrompt=true};
        if(save.ShowDialog()!=true)return;
        string path=save.FileName;
        _=Run(async ct=>{
            if(item.Kind=="text")await File.WriteAllTextAsync(path,item.Text,ct);
            else File.Copy(await Local(active,item,ct),path,true);
        });
    }
    private void Copy()
    {
        var active=store;var item=Selected;
        if(item.Kind=="text"){System.Windows.Clipboard.SetText(item.Text);status.Text="已复制。";return;}
        string output="";
        _=Run(async ct=>{
            string source=await Local(active,item,ct);
            string path=Directory.CreateDirectory(Path.Combine(DavAccount.Home,"exports",item.Hash)).FullName;
            output=Path.Combine(path,item.SafeName());
            File.Copy(source,output,true);
        },false,()=>{var data=new DataObject();data.SetFileDropList(new(){output});CopyFromLibrary(data);status.Text="文件已复制。切到目标应用按 Ctrl + V 粘贴。";});
    }
    private void Preview()
    {
        var active=store;var item=Selected;
        HidePreview();
        if(item.Kind is "image" or "video"){PreviewMedia(active,item);return;}
        string body="";
        _=Run(async ct=>{
            body=item.Kind=="text"?item.Text:OfficePreview.Read(await Local(active,item,ct),item.Filename,ct);
        },false,()=>{
            if(!IsVisible)return;
            preview.Text=body;preview.Visibility=Visibility.Visible;
            ShowPage(document);
            status.Text=item.Kind=="text"?"":"仅显示文档文字摘要，最多 32000 字。表格不计算公式，格式以原件为准。";
        });
    }
    private void Pdf()
    {
        var active=store;var item=Selected;
        if(!item.Filename.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase)||!int.TryParse(page.Text,out int number)||number<=0)
            throw new InvalidDataException("请选择 PDF 并输入正整数页码。");
        int count=0; BitmapImage? image=null;
        _=Run(async ct=>{
            string source=await Local(active,item,ct);
            string temp=Path.Combine(DavAccount.Home,LibraryItem.Uuid()+".png");
            try
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var start=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"SuperAssistPageRenderer.exe"))
                {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
                start.ArgumentList.Add(source); start.ArgumentList.Add(number.ToString(System.Globalization.CultureInfo.InvariantCulture));start.ArgumentList.Add(temp);
                using var job=Process.Start(start)??throw new InvalidDataException("无法启动 PDF 组件。");
                try{await job.WaitForExitAsync(timeout.Token);}
                catch(OperationCanceledException){if(!job.HasExited)job.Kill();throw;}
                if(job.ExitCode!=0||!int.TryParse(await job.StandardOutput.ReadToEndAsync(ct),out count))
                    throw new InvalidDataException(job.ExitCode==2?"超出 PDF 页数。":"无法导出，请检查 PDF 是否损坏或加密。");
                using var file=File.OpenRead(temp);
                image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=file;image.EndInit();image.Freeze();
            }
            finally{File.Delete(temp);}
        },false,()=>{var data=new DataObject();data.SetImage(image!);CopyFromLibrary(data);status.Text=$"已复制第 {number} 页图片，共 {count} 页。";});
    }
    private int queued=-1;
    public void ShowAttachments()=>ShowChannel(1);
    public void ShowLibrary()=>ShowChannel(0);
    private void ShowChannel(int target)
    {
        if(disposed)return;
        if(busy){queued=target;return;}
        if(demo){channel.SelectedIndex=target;Groups();UpdateConnection();return;}
        if(mode==target)
        {
            if(editor.Visibility!=Visibility.Visible && home.Visibility!=Visibility.Visible){HidePreview();ShowPage(home);}
            return;
        }
        if(editor.Visibility==Visibility.Visible && (title.Text!=(editing?.Title??"") || text.Text!=(editing?.Text??"") || EditedCategory!=(editing?.Category??Category)) &&
            MessageBox.Show("放弃未保存的编辑并切换资料库？","切换资料库",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        HidePreview();
        channel.SelectedIndex=target;
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        if(demo){shutdown.Dispose();return;}
        HidePreview();poll.Stop();DavAccount.Changed-=AccountChanged;
        LanAttachments.ReceiveFileAsync=null;LanAttachments.ExpireAsync=null;
        BaiduAccess.Deactivate();BaiduAccess.EndLogin();
        shutdown.Cancel();StopHabits();shutdown.Dispose();
        if(baidu!=null&&!baidu.Persistent)_=Revoke(baidu);
    }
}
