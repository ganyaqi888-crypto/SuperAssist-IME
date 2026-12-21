using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace SuperAssist;

internal record BarItem(string Id,string Label,string Icon);
internal sealed record BarLayout
{
    internal static readonly BarItem[] Tools=[
        new("library","资料库","\uE8B7"),new("settings","输入设置","\uE713"),new("mode","中英文","中"),
        new("width","全角与半角","◐"),new("punct","中英文标点","。，"),new("emoji","常用表情","\uE899"),
        new("mic","语音输入 · 右键取消","\uE720"),new("translate","翻译","译"),new("clipboard","剪贴板","\uE77F"),new("ink","鼠标手写","写"),
        new("cliptranslate","翻译剪贴板文字","\uE8C8"),new("archive","附件剪贴板","\uE723"),
        new("voice","长文听写与纠错","\uE7C8"),
        new("english","开关英文补全","Ab"),new("gloss","切换释义与拼音","注"),
        new("calc","计算器","\uE8EF"),new("memo","记事本","\uE70B"),new("systemmemo","系统记事本","\uE756"),new("folder","常用文件夹","\uE8DA")];
    public string[] Order {get;init;}=Tools.Take(10).Select(t=>t.Id).Append("memo").ToArray();
    public int LayoutRevision {get;init;}
    public bool Enabled {get;init;}=true;
    public bool Auto {get;init;}=true;
    public double X {get;init;}=-1;
    public double Y {get;init;}=-1;
    public int Size {get;init;}=34;
    public string Folder {get;init;}="";
    public bool Dark {get;init;}
    static string Config=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SuperAssist","toolbar.json");
    internal BarLayout Clean()=>this with {
        Order=(Order??[]).Where(id=>Tools.Any(t=>t.Id==id)).Distinct().ToArray(),
        Size=Size is 28 or 34 or 42?Size:34,
        Folder=Folder is {Length:>2 and <260} && char.IsAsciiLetter(Folder[0]) && Folder[1]==':' && Folder[2]=='\\'?Folder:"",
        X=double.IsFinite(X)?X:-1,Y=double.IsFinite(Y)?Y:-1
    };
    public static BarLayout Load()
    {
        try{
            var f=new FileInfo(Config);
            if(f.Exists && f.Length<8192 && f.LinkTarget==null)
            {
                var stored=(JsonSerializer.Deserialize<BarLayout>(File.ReadAllBytes(Config))??new()).Clean();
                return stored.UpgradeDefault();
            }
        }catch{}
        return new();
    }
    internal BarLayout UpgradeDefault()
    {
        // Show the new pen only for the untouched 1.4 layout. Respect later removals.
        if(LayoutRevision==0&&Order.SequenceEqual(Tools.Take(9).Select(t=>t.Id)))
            return this with{LayoutRevision=2,Order=[..Order,"ink","memo"]};
        if(LayoutRevision<2&&Order.SequenceEqual(Tools.Take(10).Select(t=>t.Id)))
            return this with{LayoutRevision=2,Order=[..Order,"memo"]};
        return this;
    }
    public void Save()
    {
        var dir=Directory.CreateDirectory(Path.GetDirectoryName(Config)!);
        var tmp=Path.Combine(dir.FullName,Guid.NewGuid().ToString("N")+".tmp");
        try { File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(Clean() with{LayoutRevision=2}));File.Move(tmp,Config,true); }
        finally {File.Delete(tmp);}
    }
    internal static bool Test()
    {
        var old=new BarLayout{Order=Tools.Take(9).Select(t=>t.Id).ToArray()};
        if(!old.UpgradeDefault().Order.Contains("ink")||(old with{LayoutRevision=1}).UpgradeDefault().Order.Contains("ink"))return false;
        var sample=new BarLayout{Order=["translate","library","library","fake","mode"],Size=9};
        for(int i=0;i<5000;i++)
        {
            sample=JsonSerializer.Deserialize<BarLayout>(JsonSerializer.SerializeToUtf8Bytes(sample))!.Clean();
            if(!sample.Order.SequenceEqual(new[]{"translate","library","mode"})||sample.Size!=34)return false;
        }
        return Tools.Select(t=>t.Id).Distinct().Count()==Tools.Length && new BarLayout().Order.Contains("translate") && new BarLayout().Order.Contains("ink");
    }
}

internal sealed class BarEditor : UserControl
{
    readonly ListBox list=new(){Height=238,BorderThickness=new Thickness(1),};
    readonly CheckBox show=new(){Content="显示悬浮栏"},auto=new(){Content="只在使用本输入法时显示"},dark=new(){Content="深色背景"};
    readonly ComboBox size=new(){ItemsSource=new[]{"紧凑","标准","宽松"},MinWidth=94,Padding=new Thickness(6)};
    readonly TextBlock folder=new(){TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=370,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock msg=Fluent.Label("","Secondary",13);
    readonly FloatingBar bar;
    static Button ActionButton(string label,Action action)
    {
        var b=new Button{Content=label,Tag=label=="保存并应用"?"primary":null,Margin=new Thickness(4),Padding=new Thickness(14,6,14,6)};
        b.Click+=(_,_)=>action();return b;
    }
    public BarEditor(FloatingBar bar)
    {
        this.bar=bar;
        var view=new StackPanel{Margin=new Thickness(10)};
        Content=new ScrollViewer{Content=view,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var options=new WrapPanel();
        foreach(var c in new Control[]{show,auto,dark,size}){c.Margin=new Thickness(0,5,16,10);c.VerticalAlignment=VerticalAlignment.Center;options.Children.Add(c);}
        view.Children.Add(options);
        view.Children.Add(new TextBlock{Text="勾选要放在栏上的工具，用上下箭头调整位置。其余工具都在「更多」里。",Margin=new Thickness(0,4,0,10),TextWrapping=TextWrapping.Wrap});
        view.Children.Add(list);
        view.Children.Add(new WrapPanel{Children={
            ActionButton("↑ 上移",()=>Move(-1)),ActionButton("↓ 下移",()=>Move(1)),
            ActionButton("恢复默认",()=>Fill(new())),ActionButton("保存并应用",Save)}});
        view.Children.Add(new WrapPanel{Children={ActionButton("选择常用文件夹",Pick),folder}});
        view.Children.Add(new TextBlock{Text="拖动左侧点阵可移动工具栏，点最右侧箭头可折叠。位置和偏好仅保存在这台电脑上。",Margin=new Thickness(0,10,0,10),TextWrapping=TextWrapping.Wrap});
        view.Children.Add(msg);
        Fill(bar.Layout);
    }
    public void Fill(BarLayout value)
    {
        list.Items.Clear();show.IsChecked=value.Enabled;auto.IsChecked=value.Auto;dark.IsChecked=value.Dark;
        folder.Text=value.Folder;size.SelectedIndex=Array.IndexOf(new[]{28,34,42},value.Size);
        foreach(var id in value.Order.Concat(BarLayout.Tools.Select(t=>t.Id)).Distinct())
        {
            var t=BarLayout.Tools.Single(x=>x.Id==id);
            var c=new CheckBox{Content=t.Label,Tag=id,Padding=new Thickness(6,1,12,1),Margin=new Thickness(8,2,8,2),IsChecked=value.Order.Contains(id)};
            c.Click+=(_,_)=>list.SelectedItem=c;list.Items.Add(c);
        }
        list.SelectedIndex=0;
    }
    void Move(int delta)
    {
        int i=list.SelectedIndex,j=i+delta;
        if(i<0||j<0||j>=list.Items.Count)return;
        var item=list.Items[i];list.Items.RemoveAt(i);list.Items.Insert(j,item);
        list.SelectedIndex=j;list.ScrollIntoView(item);
    }
    void Pick()
    {
        var d=new OpenFolderDialog{Title="选择本机常用文件夹"};
        if(d.ShowDialog()==true)folder.Text=d.FolderName;
    }
    void Save()
    {
        var order=list.Items.Cast<CheckBox>().Where(c=>c.IsChecked==true).Select(c=>(string)c.Tag).ToArray();
        var next=(bar.Layout with{Order=order,Size=new[]{28,34,42}[size.SelectedIndex],Enabled=show.IsChecked==true,
            Auto=auto.IsChecked==true, Dark=dark.IsChecked==true,Folder=folder.Text}).Clean();
        if(next.Order.Contains("folder")&&next.Folder==""){msg.Text="请先选择本机文件夹。";return;}
        try{next.Save();bar.Apply(next);msg.Text="已保存。切回输入框即可使用。";}
        catch(Exception){msg.Text="未能保存布局，请检查本机用户目录。";}
    }
}
