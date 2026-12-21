using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace SuperAssist;

internal sealed class InputOptions : UserControl
{
    readonly string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SuperAssist-Windows");
    readonly List<Action> collect=new();
    readonly TextBlock notice=Note("更改后请保存输入偏好。");
    static Brush Tone(string hex,Brush contrast)=>SystemParameters.HighContrast
        ?contrast:new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    static readonly Brush Secondary=Tone("#565B66",SystemColors.WindowTextBrush);
    static readonly Brush Surface=Tone("#F6F7F9",SystemColors.WindowBrush);
    static readonly Brush Divider=Tone("#E3E5EA",SystemColors.WindowFrameBrush);
    static TextBlock Note(string text)=>new()
    {
        Text=text,FontSize=13,Foreground=Secondary,TextWrapping=TextWrapping.Wrap,
        VerticalAlignment=VerticalAlignment.Center
    };
    static TextBlock Heading(string title)
    {
        var heading=new TextBlock{Text=title,FontSize=15,FontWeight=FontWeights.SemiBold,
            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,20,3)};
        AutomationProperties.SetHeadingLevel(heading,AutomationHeadingLevel.Level2);
        return heading;
    }
    static Border Group(UIElement heading,params UIElement[] rows)
    {
        var panel=new StackPanel{Children={heading}};
        for(int i=0;i<rows.Length;i++)
        {
            if(i>0)panel.Children.Add(new Border{Height=1,Background=Divider});
            panel.Children.Add(rows[i]);
        }
        return new Border{Child=panel,CornerRadius=new CornerRadius(12),Background=Surface,
            Padding=new Thickness(14,9,14,5),Margin=new Thickness(5,0,5,9)};
    }
    static DockPanel Row(string caption,Control control)
    {
        AutomationProperties.SetName(control,caption);
        var row=new DockPanel{MinHeight=35};
        DockPanel.SetDock(control,Dock.Right);
        row.Children.Add(control);
        row.Children.Add(new TextBlock{Text=caption,VerticalAlignment=VerticalAlignment.Center,
            Margin=new Thickness(0,0,8,0),TextWrapping=TextWrapping.Wrap});
        return row;
    }
    static Expander Details(string title,UIElement content)=>new()
    {
        Header=title,Content=content,Margin=new Thickness(5,0,5,6),
        HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(12,9,12,12)
    };
    static Dictionary<string,string> Load(string file)
    {
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(!File.Exists(file))return result;
        Validate(file,65536);
        foreach(var line in File.ReadLines(file))
        {
            var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
            if(pair.Length==2 && pair[0].Length>0)result[pair[0]]=pair[1];
        }
        return result;
    }
    void Save(string name,IEnumerable<string> rows)
    {
        Directory.CreateDirectory(home);
        string target=Path.Combine(home,name),tmp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {File.WriteAllLines(tmp,rows,new UTF8Encoding(false));File.Move(tmp,target,true);}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal string LastNotice=>notice.Text;
    public InputOptions(string? isolatedHome=null)
    {
        if(isolatedHome!=null)home=isolatedHome;
        try {Build();}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Content=new TextBlock{Text="偏好文件正在使用或格式不受支持，已保留原文件。请稍后退出桌面助手重新打开。",TextWrapping=TextWrapping.Wrap};
        }
    }
    static void Validate(string path,long max)
    {
        var f=new FileInfo(path);
        if(f.Exists&&(f.Length>max||(f.Attributes&FileAttributes.ReparsePoint)!=0))throw new InvalidDataException();
    }
    CheckBox? english;
    ComboBox? gloss,display;
    public bool Toggle(string id)
    {
        if(english==null||gloss==null||display==null)return false;
        try{
            bool word=id=="english";
            var file=word?"input-features.ini":"settings.ini";
            var values=Load(Path.Combine(home,file));
            if(word)values["english"]=english.IsChecked==true?"0":"1";
            else{
                values["schema"]="1";
                values["candidate_comment_content"]=gloss.SelectedIndex==1?"pinyin":"gloss";
                values["candidate_comments"]="show";
            }
            Save(file,values.Select(p=>p.Key+"="+p.Value));
            if(word)english.IsChecked=values["english"]=="1";
            else{gloss.SelectedIndex=values["candidate_comment_content"]=="gloss"?1:0;display.SelectedIndex=0;}
            notice.Text=word?(english.IsChecked==true?"英文补全已开":"英文补全已关"):(gloss.SelectedIndex==1?"显示英文释义":"显示拼音");
            return true;
        }catch(Exception){notice.Text="保存失败，请稍后重试。";return false;}
    }
    internal static bool CheckToggles()
    {
        var root=Directory.CreateTempSubdirectory("SA-Options-");
        try{
            var file=Path.Combine(root.FullName,"input-features.ini");
            var settings=Path.Combine(root.FullName,"settings.ini");
            File.WriteAllText(file,"learning=1\n");
            File.WriteAllText(settings,"candidate_comment_content=gloss\n");
            var p=new InputOptions(root.FullName);
            for(int i=0;i<20;i++){
                if(!p.Toggle("english")||!p.Toggle("gloss"))return false;
                var data=Load(file);
                if(data["learning"]!="1"||data["english"]!=(i%2).ToString()||
                   Load(settings)["candidate_comment_content"]!=(i%2==0?"pinyin":"gloss"))return false;
            }
            return true;
        }finally{root.Delete(true);}
    }
    void Build()
    {
        var settings=Load(Path.Combine(home,"settings.ini"));
        var flags=Load(Path.Combine(home,"input-features.ini"));
        settings["schema"]="1";
        CheckBox Check(Dictionary<string,string> file,string key,string label,bool value=true,bool toggle=true)
        {
            var box=new CheckBox
            {
                Content=label,Tag=toggle?"switch":null,MinHeight=toggle?35:28,
                VerticalContentAlignment=VerticalAlignment.Center,
                IsChecked=file.TryGetValue(key,out var saved)?saved.ToLowerInvariant() is "1" or "on" or "true":value
            };
            if(key=="english")english=box;
            collect.Add(()=>file[key]=box.IsChecked==true?"1":"0");
            return box;
        }
        DockPanel Choice(string key,string caption,string[] labels,string[] ids,int fallback=0)
        {
            var choices=new ComboBox{ItemsSource=labels,MinWidth=130,MinHeight=29,Padding=new Thickness(9,3,9,3),
                VerticalAlignment=VerticalAlignment.Center};
            if(key=="candidate_comment_content")gloss=choices;
            if(key=="candidate_comments")display=choices;
            var index=Array.IndexOf(ids,settings.GetValueOrDefault(key));
            if(index<0 && settings.TryGetValue(key,out var existing))
            {
                index=ids.Length;
                ids=[..ids,existing]; choices.ItemsSource=labels.Append("沿用原设置").ToArray();
            }
            choices.SelectedIndex=index>=0?index:fallback;
            collect.Add(()=>settings[key]=ids[choices.SelectedIndex]);
            return Row(caption,choices);
        }

        var input=Group(Heading("拼音输入"),
            Choice("input_scheme","拼音方案",["全拼与简拼","小鹤双拼","自然码","智能 ABC","拼音加加","手道双拼"],["pinyin","double","ziranma","znabc","jiajia","shoudao"]),
            Check(settings,"smart_pinyin","智能选词与纠错"),
            Check(settings,"shift_toggle","Shift 切换中英文"),
            Check(settings,"punctuation_paging","逗号句号翻页"),
            Check(flags,"numeric","数字转换"),
            Check(flags,"english","拼音下方补全英文单词"));
        string[] sizes=Enumerable.Range(12,13).Select(v=>v.ToString()).ToArray();
        var candidates=Group(Heading("候选窗口"),
            Choice("theme","候选配色",["跟随系统","浅色","深色"],["system","light","dark"]),
            Choice("candidate_layout","排列方式",["竖排","横排","折行"],["vertical","horizontal","wrap"]),
            Choice("font_size","候选字号",sizes,sizes,6),
            Choice("candidate_comments","显示注释",["显示","自动","隐藏"],["show","auto","hide"]),
            Choice("candidate_comment_content","注释内容",["读音","英文释义"],["pinyin","gloss"]),
            Check(settings,"candidate_follow","候选框跟随光标"));
        var columns=new UniformGrid{Columns=2,Children={input,candidates}};
        columns.SizeChanged+=(_,e)=>columns.Columns=e.NewSize.Width<560?1:2;

        var learning=new WrapPanel{Children={Heading("联想与学习")}};
        foreach(var feature in new[]{Check(flags,"prediction","上屏联想",toggle:false),
            Check(flags,"continuous","连续联想",value:false,toggle:false),Check(flags,"learning","记录确认选择",toggle:false)})
        {
            feature.Margin=new Thickness(0,0,20,0);
            learning.Children.Add(feature);
        }
        var weight=new Slider{Tag="weight",Minimum=0,Maximum=100,Value=int.TryParse(flags.GetValueOrDefault("personal_weight"),out var n)?n:70,
            SmallChange=5,TickFrequency=5,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(weight,"个人联想权重");
        var value=new TextBlock{Text=weight.Value.ToString("0"),MinWidth=34,TextAlignment=TextAlignment.Right,
            FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
        weight.ValueChanged+=(_,_)=>value.Text=weight.Value.ToString("0");
        var line=new DockPanel{MinHeight=32};
        line.Children.Add(new TextBlock{Text="个人联想权重",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,16,0)});
        DockPanel.SetDock(value,Dock.Right);
        line.Children.Add(value);
        line.Children.Add(weight);
        collect.Add(()=>flags["personal_weight"]=weight.Value.ToString("0"));
        var body=new StackPanel{Children={columns,Group(learning,line)}};
        var fuzzy=Path.Combine(home,"spelling.pending.txt");
        Validate(fuzzy,65536);
        var selected=File.Exists(fuzzy)?File.ReadAllLines(fuzzy).Select(s=>s.Split('#')[0].Trim().ToLowerInvariant()).Where(s=>s.Length>0).ToHashSet():new HashSet<string>();
        WrapPanel Sounds(params string[] ids)
        {
            var group=new WrapPanel();
            foreach(var id in ids)
            {
                var check=new CheckBox{Content=id.Replace("_"," / "),IsChecked=selected.Contains(id),MinWidth=102,MinHeight=32};
                group.Children.Add(check);
                collect.Add(()=>{if(check.IsChecked==true)selected.Add(id);else selected.Remove(id);});
            }
            return group;
        }
        body.Children.Add(Details("模糊拼音",new StackPanel{Children={
            Note("声母"),Sounds("z_zh","c_ch","s_sh","n_l","f_h","r_l"),
            Note("韵母"),Sounds("an_ang","en_eng","in_ing","ian_iang","uan_uang")}}));

        var file=Path.Combine(home,"phrases.tsv");
        Validate(file,4*1024*1024);
        var shortcuts=new TextBox{AcceptsReturn=true,Height=128,Margin=new Thickness(0,8,0,0),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalContentAlignment=VerticalAlignment.Top,Text=File.Exists(file)?File.ReadAllText(file):""};
        const string hint="每行输入小写拼音码、空格和短语，例如「dz 收货地址」。请勿录入密码或验证码。";
        AutomationProperties.SetName(shortcuts,"个人快捷短语");
        AutomationProperties.SetHelpText(shortcuts,hint);
        var phrasesPanel=Details("个人快捷短语",new StackPanel{Children={Note(hint),shortcuts}});
        body.Children.Add(phrasesPanel);
        var apply=new Button{Content="保存输入偏好",Tag="primary",Padding=new Thickness(16,7,16,7),
            Margin=new Thickness(12,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        apply.Click+=(_,_)=>{
            try
            {
                var phrases=new List<string>();
                int rowNumber=0;
                foreach(var raw in shortcuts.Text.Split('\n'))
                {
                    rowNumber++;
                    var row=raw.Trim();if(row.Length==0)continue;
                    if(row.StartsWith('#')){phrases.Add(row);continue;}
                    var i=row.IndexOfAny([' ','\t']);
                    if(i<1||i>48||row[..i].Any(c=>c<'a'||c>'z')||row[(i+1)..].Trim().Any(char.IsControl)||Encoding.UTF8.GetByteCount(row[(i+1)..])>400||phrases.Count>=1000)
                    {
                        phrasesPanel.IsExpanded=true;
                        Dispatcher.InvokeAsync(()=>{
                            if(rowNumber>shortcuts.LineCount)return;
                            shortcuts.Focus();
                            shortcuts.Select(shortcuts.GetCharacterIndexFromLineIndex(rowNumber-1),raw.TrimEnd('\r').Length);
                            shortcuts.ScrollToLine(rowNumber-1);
                            shortcuts.BringIntoView();
                        },DispatcherPriority.Loaded);
                        throw new FormatException($"检查快捷短语第 {rowNumber} 行。编码只用小写字母，每条限 400 字节，最多 1000 条。");
                    }
                    phrases.Add(row[..i]+"\t"+row[(i+1)..].Trim());
                }
                foreach(var action in collect)action();
                Save("settings.ini",settings.Select(p=>p.Key+"="+p.Value));
                Save("input-features.ini",flags.Select(p=>p.Key+"="+p.Value));
                Save("spelling.pending.txt",selected);Save("phrases.tsv",phrases);
                notice.Text="已保存。稍后对新输入生效，已有学习记录保留。";
            }
            catch(Exception e){notice.Text=e.Message;}
        };
        var migrate=new Button{Content="从本机文件夹导入选词记录",Margin=new Thickness(0,9,0,0),
            Padding=new Thickness(12,6,12,6),HorizontalAlignment=HorizontalAlignment.Left};
        body.Children.Add(Details("首次迁移学习记录",new StackPanel{Children={
            Note("请先切换到其他输入法。只导入缺少的确认短语、纠错和联想记录，已有文件整份跳过。"),migrate}}));
        migrate.Click+=async (_,_)=>{
            var dialog=new Microsoft.Win32.OpenFolderDialog{Title="选择本机的学习记录目录"};
            if(dialog.ShowDialog()!=true)return;
            var path=dialog.FolderName;
            if(path.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(path)!).DriveType==DriveType.Network)
            { notice.Text="请先将记录放在本地磁盘。";return; }
            migrate.IsEnabled=false;
            try{
                var count=await System.Threading.Tasks.Task.Run(()=>HistoryImport.Import(path,home));
                notice.Text=count>0?$"已导入 {count} 条，重新打开要打字的应用后使用。":"无可导入的新记录，已有学习文件保持原样。";
            }catch(Exception){notice.Text="读取失败或学习记录正在写入。请稍后重试，已有文件不会被替换。";}
            finally{migrate.IsEnabled=true;}
        };
        AutomationProperties.SetLiveSetting(notice,AutomationLiveSetting.Polite);
        var foot=new DockPanel{Margin=new Thickness(5,9,5,2)};
        DockPanel.SetDock(apply,Dock.Right);
        foot.Children.Add(apply);
        foot.Children.Add(notice);
        var outer=new Grid();
        outer.RowDefinitions.Add(new RowDefinition());
        outer.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        outer.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false});
        Grid.SetRow(foot,1);
        outer.Children.Add(foot);
        Content=outer;
    }
}
