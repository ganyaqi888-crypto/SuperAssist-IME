using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SuperAssist;

internal static class Fluent
{
    internal static T Tone<T>(this T item, DependencyProperty p,string token) where T:FrameworkElement {
        item.SetResourceReference(p,token);return item;
    }
    internal static TextBlock Label(string name,string tone="Ink",double size=14)=>new TextBlock{
        Text=name,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,FontSize=size
    }.Tone(TextBlock.ForegroundProperty,tone);
    internal static TextBlock Symbol(string code,string color="Secondary",double size=16)=>Label(code,color,size)
        .Tone(TextBlock.FontFamilyProperty,"SymbolFont");
    internal static Border Card(UIElement item)=>new Border{
        Child=item,Margin=new Thickness(0,0,0,8),Padding=new Thickness(16,12,16,12),CornerRadius=new CornerRadius(8)
    }.Tone(Border.BackgroundProperty,"Surface");
    internal static void Name(FrameworkElement control,string title){
        AutomationProperties.SetName(control,title);control.ToolTip=title;
    }
    internal static Button Button(string label,Action action,string tag=""){
        var b=new Button{Content=label,Tag=tag,MinHeight=32};
        b.Click+=(_,_)=>action();return b;
    }
    internal static void Pin(Window window,DockPanel top){
        var pin=new System.Windows.Controls.Primitives.ToggleButton{Content="\uE718",Focusable=true,Cursor=Cursors.Hand};
        pin.SetResourceReference(FrameworkElement.StyleProperty,"Pin");
        pin.SetResourceReference(Control.FontFamilyProperty,"SymbolFont");
        void Sync(){
            pin.IsChecked=window.Topmost;
            pin.Content=window.Topmost?"\uE77A":"\uE718";
            Name(pin,window.Topmost?"取消置顶":"窗口置顶");
        }
        var property=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Window.TopmostProperty,typeof(Window));
        EventHandler changed=(_,_)=>Sync();
        property.AddValueChanged(window,changed);
        window.Closed+=(_,_)=>property.RemoveValueChanged(window,changed);
        Sync();
        pin.Click+=(_,_)=>window.Topmost=pin.IsChecked==true;
        DockPanel.SetDock(pin,Dock.Right);top.Children.Add(pin);
    }
}

internal sealed class SettingsView:Grid
{
    readonly ListBox nav=new(){Background=Brushes.Transparent,BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
    readonly TextBox search=new(){Height=32,MinWidth=64,Padding=new Thickness(8,3,8,3)};
    readonly ContentControl page=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
    readonly TextBlock heading=Fluent.Label("输入与学习","Ink",21);
    readonly (string name,string glyph,string keywords,UIElement view)[] pages;
    readonly Action refreshBar;
    readonly DockPanel head=new(){Margin=new Thickness(4,0,0,12)};
    internal void BindPin(Window win){head.Children.Remove(heading);Fluent.Pin(win,head);head.Children.Add(heading);}
    internal SettingsView(InputOptions input,BarEditor layout,UIElement help,Action refresh,Action<string> open,Action exit)
    {
        refreshBar=refresh;
        pages=[
            ("输入与学习","\uE765","拼音 联想 数字 模糊音 纠错 习惯 候选 注释 快捷键 记录 导入 词库 词组 英文 Shift 标点",input),
            ("外观与主题","\uE790","浅色 深色 颜色 系统 强调色",ThemePage()),
            ("悬浮工具栏","\uE8A9","布局 图标 排序 常用文件夹 大小 自定义 截图 快捷键",layout),
            ("工具与同步","\uE74C","AI 模型 API DeepSeek 翻译 资料库 剪贴板 配对 同步 网盘 语音 手写",Tools(open)),
            ("帮助与隐私","\uE897","数据 使用 关于 安全 隐私 云",help)
        ];
        ColumnDefinitions.Add(new(){Width=new GridLength(192)});
        ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        var left=new DockPanel{Margin=new Thickness(12,12,8,12)};
        var right=new DockPanel{Margin=new Thickness(12,12,16,12)};
        Grid.SetColumn(right,1);Children.Add(left);Children.Add(right);
        void Top(DockPanel parent,FrameworkElement child){DockPanel.SetDock(child,Dock.Top);parent.Children.Add(child);}
        var name=Fluent.Label("超级助手","Ink",18);name.FontWeight=FontWeights.SemiBold;
        var brand=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(4,0,0,16)};
        var symbol=Fluent.Symbol("\uE765","Accent",23);symbol.Margin=new Thickness(0,0,8,0);
        brand.Children.Add(symbol);brand.Children.Add(name);Top(left,brand);
        Fluent.Name(search,"搜索设置  (Ctrl+F)");
        var hint=Fluent.Label("搜索设置","Secondary",13);hint.IsHitTestVisible=false;hint.Margin=new Thickness(10,0,0,0);
        Top(left,new Grid{Margin=new Thickness(0,0,0,12),Children={search,hint}});
        var quit=Fluent.Button("退出桌面助手",exit,"text");
        DockPanel.SetDock(quit,Dock.Bottom);left.Children.Add(quit);
        ScrollViewer.SetHorizontalScrollBarVisibility(nav,ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(nav,"设置分类");left.Children.Add(nav);

        heading.FontWeight=FontWeights.SemiBold;AutomationProperties.SetHeadingLevel(heading,AutomationHeadingLevel.Level1);
        Top(right,head);head.Children.Add(heading);right.Children.Add(page);
        for(int i=0;i<pages.Length;i++){
            var info=pages[i];var icon=Fluent.Symbol(info.glyph,"Ink");icon.Margin=new Thickness(0,0,12,0);
            var entry=new ListBoxItem{Tag=i,MinHeight=40,Padding=new Thickness(12,8,4,8),Margin=new Thickness(0,0,0,4),
                Content=new StackPanel{Orientation=Orientation.Horizontal,Children={icon,Fluent.Label(info.name)}}};
            AutomationProperties.SetName(entry,info.name);nav.Items.Add(entry);
        }
        nav.SelectionChanged+=(_,e)=>{
            if(e.OriginalSource!=nav)return;
            int index=nav.SelectedIndex;
            if(index<0){heading.Text="搜索设置";page.Content=Fluent.Label("没有匹配的设置，试试「拼音」或「同步」。","Secondary");return;}
            if(index==2)refreshBar();
            heading.Text=pages[index].name;page.Content=pages[index].view;
        };
        search.TextChanged+=(_,_)=>{
            var query=search.Text.Trim();hint.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            int first=-1;
            for(int i=0;i<pages.Length;i++){
                bool match=(pages[i].name+" "+pages[i].keywords).Contains(query,StringComparison.OrdinalIgnoreCase);
                ((ListBoxItem)nav.Items[i]).Visibility=match?Visibility.Visible:Visibility.Collapsed;
                if(first<0&&match)first=i;
            }
            nav.SelectedIndex=first;
        };
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control){search.Focus();search.SelectAll();e.Handled=true;}
            if(e.Key==Key.Escape&&search.IsKeyboardFocused&&search.Text.Length>0){search.Clear();e.Handled=true;}
            if(e.Key==Key.Enter&&search.IsKeyboardFocused&&nav.SelectedItem is ListBoxItem row){row.Focus();e.Handled=true;}
        };
        nav.SelectedIndex=0;
    }
    internal void Select(int index){search.Clear();nav.SelectedIndex=index;}
    internal void CheckSearch()
    {
        foreach(var (term,expected) in new[]{("拼音",0),("深色",1),("布局",2),("api",3),("配对",3),("隐私",4),("不存在的选项",-1)}){
            search.Text=term;
            if(nav.SelectedIndex!=expected||page.Content==null||
                expected>=0&&page.Content!=pages[expected].view)throw new InvalidOperationException("Settings search");
        }
        Select(0);
    }
    static ScrollViewer Scroll(UIElement body)=>new(){Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    static UIElement ThemePage()
    {
        var body=new StackPanel();
        var color=new ComboBox{ItemsSource=new[]{"跟随 Windows","浅色","深色"},SelectedIndex=Appearance.Mode,MinWidth=140};
        Fluent.Name(color,"桌面工具配色");
        var row=new DockPanel();DockPanel.SetDock(color,Dock.Right);row.Children.Add(color);
        row.Children.Add(Fluent.Label("桌面工具配色"));
        body.Children.Add(Fluent.Card(row));
        var system=new CheckBox{Content="使用 Windows 强调色",IsChecked=Appearance.AccentFromSystem,Tag="switch",HorizontalContentAlignment=HorizontalAlignment.Stretch};
        body.Children.Add(Fluent.Card(system));
        var status=Fluent.Label("更改立即生效，仅保存在这台电脑。候选窗口和悬浮栏也可单独设置。","Secondary",13);
        body.Children.Add(status);
        void Save(){if(!Appearance.Set(color.SelectedIndex,system.IsChecked==true))status.Text="外观设置未保存，请检查本机目录权限。";}
        color.SelectionChanged+=(_,_)=>Save();system.Click+=(_,_)=>Save();
        return Scroll(body);
    }
    static UIElement Tools(Action<string> open)
    {
        var body=new StackPanel();
        foreach(var (id,title,detail) in new[]{
            ("api","AI 服务","模型、接口和密钥"),("translate","翻译","离线翻译与 AI 校译"),
            ("clipboard","剪贴板","统一历史、设备配对与百度网盘"),("memo","记事本","随手记、日程提醒、AI 摘要和润色"),("library","常用资料库","分类、搜索与百度网盘"),
            ("archive","剪贴板附件","图片、视频、PDF 和文件"),("ink","鼠标手写","识别笔迹、组合文字"),
            ("capture","截图与标注","框选、贴图、文字识别与翻译"),("voice","语音听写","本地转写、录音与实时中英互译")}){
            var row=new DockPanel();
            var button=Fluent.Button("打开",()=>open(id));Fluent.Name(button,"打开"+title);
            DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);
            row.Children.Add(new StackPanel{Children={Fluent.Label(title),Fluent.Label(detail,"Secondary",12)}});
            body.Children.Add(Fluent.Card(row));
        }
        return Scroll(body);
    }
}
