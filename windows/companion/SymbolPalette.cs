using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SuperAssist;

// Only explicit symbol selections are remembered, in process memory.
internal sealed class SymbolPalette : StackPanel
{
    const int PageSize=40;
    static readonly List<string> recent=new();
    static string Block(int start,int end){
        var s=new System.Text.StringBuilder();
        for(int i=start;i<=end;i++){
            var c=(char)i;
            if(char.IsWhiteSpace(c)||char.GetUnicodeCategory(c) is UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.Format or UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark)continue;
            s.Append(c);
        }
        return s.ToString();
    }
    static readonly (string Name,string Text)[] groups=[
        ("常用","·、。…—“”‘’《》【】（）￥$€£¥©®™°℃℉±×÷≈≠≤≥√∞㎡㎝㎏✓✔✗✘★☆♡♥○●△▲□■→←↑↓⇒⇔☎✉✈☀☁☂"),
        ("标点","·，。！？、；：…—﹏～‧‥⋯•‣⁃※§¶†‡‖‰‱‽¡¿。｡､﹑﹔﹕﹖﹗﹘﹣・／＼｜＿＠＃＆％＊＋＝｀～＾"+Block(0x2010,0x2027)),
        ("括号","〈〉《》「」『』【】〔〕〖〗〘〙〚〛（）［］｛｝“”‘’«»‹›﹙﹚﹛﹜﹝﹞⌈⌉⌊⌋⟨⟩"+Block(0x2768,0x2775)),
        ("货币","¥￥$＄€£¢₩₽₹₺฿₫₱₦₪₴₸₿¤"+Block(0x20a0,0x20cf)),
        ("单位","°℃℉′″‰‱％μΩÅℓ㎡㎥㎜㎝㎞㎎㎏㎐㎑㎒㎓㎖㎗㎧㎨㎩㎪㎫㎾㎿㏄㏎㏑㏒㏕"+Block(0x3380,0x33df)),
        ("数字","〇零一二三四五六七八九十百千万亿壹贰叁肆伍陆柒捌玖拾佰仟萬億两廿卅"+Block(0x2160,0x2188)),
        ("序号","⓪"+Block(0x2460,0x24ff)+Block(0x2776,0x2793)+Block(0x3251,0x325f)+Block(0x32b1,0x32bf)),
        ("上下标","⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻⁼⁽⁾ⁿⁱ"+Block(0x2080,0x209c)+"¼½¾"+Block(0x2150,0x215f)),
        ("数学","±×÷≠≈≤≥∞√∑∏∫∂∆∇∈∉∩∪⊂⊃∴∵π"+Block(0x2200,0x22ff)),
        ("箭头",Block(0x2190,0x21ff)+Block(0x2794,0x27be)+Block(0x2b00,0x2b11)),
        ("几何",Block(0x25a0,0x25ff)),
        ("星花","★☆✦✧✩✪✫✬✭✮✯✰✱✲✳✴✵✶✷✸✹✺✻✼✽✾✿❀❁❂❃❄❅❆❇❈❉❊❋❖❤♡♥❥❣"),
        ("勾选","✓✔✕✖✗✘☐☑☒✅❌❎⊕⊖⊗⊙⊚⊛⚠⚡⚑⚐🚩🔴🟢🟡🟠🔵🟣⚪⚫🟤"),
        ("图标",Block(0x2600,0x26ff)+Block(0x2701,0x2767)),
        ("音符","♩♪♫♬♭♮♯𝄞𝄢𝄪𝄫"),
        ("制表",Block(0x2500,0x259f)),
        ("拼音","āáǎàēéěèīíǐìōóǒòūúǔùǖǘǚǜüêńňǹḿĀÁǍÀĒÉĚÈĪÍǏÌŌÓǑÒŪÚǓÙǕǗǙǛÜÊŃŇǸḾɑɡ"),
        ("注音",Block(0x3105,0x312f)+"ˉˊˇˋ˙"),
        ("希腊","ΑΒΓΔΕΖΗΘΙΚΛΜΝΞΟΠΡΣΤΥΦΧΨΩαβγδεζηθικλμνξοπρσςτυφχψω"),
        ("俄文","Ёё"+Block(0x410,0x44f)),
        ("拉丁",Block(0xc0,0x17f)),
        ("音标",Block(0x250,0x2af)+"ˈˌːˑ"),
        ("平假名",Block(0x3041,0x3096)+"ゝゞー"),
        ("片假名",Block(0x30a1,0x30fe))];
    static readonly string[][] items=groups.Select(group=>group.Text.EnumerateRunes()
        .Select(c=>c.ToString()).Distinct().ToArray()).ToArray();
    readonly UniformGrid cells=new(){Columns=8,Rows=5,Height=190};
    readonly TextBlock number=Fluent.Label("", "Secondary",12);
    readonly Action<string,bool> choose;
    readonly Button prev,next;
    readonly List<Button> tabs=new();
    int category,page;
    static Button Key(string label,double width,Action click){
        var b=new Button{Content=label,Tag="icon",Width=width,Height=28,MinWidth=0,MinHeight=0,
            Padding=new Thickness(0),FontSize=13,Focusable=false,Cursor=System.Windows.Input.Cursors.Hand};
        b.SetResourceReference(Control.FontFamilyProperty,"StudioFont");
        b.Click+=(_,_)=>click();
        return b;
    }
    internal SymbolPalette(bool linked,Action<string,bool> chooseSymbol){
        choose=chooseSymbol;Width=320;
        var header=new DockPanel{Margin=new Thickness(2,0,2,6)};
        header.Children.Add(Fluent.Label("符号大全","Ink",15));
        var hint=Fluent.Label(linked?"单击输入 · 右键复制":"单击复制 · 滚轮翻页","Secondary",12);
        hint.HorizontalAlignment=HorizontalAlignment.Right;header.Children.Add(hint);Children.Add(header);
        var categories=new UniformGrid{Columns=5,Rows=5};
        for(int i=0;i<=groups.Length;i++){
            int id=i==groups.Length?-1:i;
            var tab=Key(id<0?"最近":groups[id].Name,62,()=>Display(id,0));
            tabs.Add(tab);categories.Children.Add(tab);
        }
        Children.Add(categories);Children.Add(cells);
        var footer=new DockPanel{Margin=new Thickness(0,4,0,0)};
        prev=Key("上一页",64,()=>Display(category,page-1));
        next=Key("下一页",64,()=>Display(category,page+1));
        DockPanel.SetDock(next,Dock.Right);footer.Children.Add(prev);footer.Children.Add(next);
        number.HorizontalAlignment=HorizontalAlignment.Center;footer.Children.Add(number);
        Children.Add(footer);
        PreviewMouseWheel+=(_,e)=>{Display(category,page-Math.Sign(e.Delta));e.Handled=true;};
        Display(0,0);
    }
    void Display(int id,int requested){
        IReadOnlyList<string> symbols=id<0?recent:items[id];
        var pages=Math.Max(1,(symbols.Count+PageSize-1)/PageSize);
        category=id;page=Math.Clamp(requested,0,pages-1);
        prev.IsEnabled=page>0;next.IsEnabled=page+1<pages;
        number.Text=symbols.Count==0?"还没有使用记录":$"{page+1} / {pages}   ·   共 {symbols.Count} 个";
        for(int i=0;i<tabs.Count;i++){
            bool active=i==(id<0?groups.Length:id);
            tabs[i].SetResourceReference(Control.ForegroundProperty,active?"Accent":"Secondary");
            tabs[i].FontWeight=active?FontWeights.Bold:FontWeights.Normal;
        }
        cells.Children.Clear();
        foreach(var value in symbols.Skip(page*PageSize).Take(PageSize)){
            void Pick(bool copy){
                recent.Remove(value);recent.Insert(0,value);
                if(recent.Count>PageSize)recent.RemoveAt(PageSize);
                choose(value,copy);
            }
            var b=Key(value,38,()=>Pick(false));b.Height=36;b.FontSize=21;
            b.FontFamily=new FontFamily("Segoe UI Symbol, Microsoft YaHei UI, Segoe UI Emoji");
            b.ToolTip=$"{value}    U+{char.ConvertToUtf32(value,0):X4}    右键复制";
            AutomationProperties.SetName(b,b.ToolTip.ToString());
            b.PreviewMouseRightButtonDown+=(_,e)=>{e.Handled=true;Pick(true);};
            cells.Children.Add(b);
        }
    }
    internal static bool Check(){
        var panel=new SymbolPalette(false,(_,_)=>{});
        Console.WriteLine($"Symbol palette {items.Length} groups {items.SelectMany(a=>a).Distinct().Count()} distinct symbols");
        if(items.SelectMany(a=>a).Distinct().Count()<1200 || items[0][0]!="·")return false;
        for(int i=0;i<items.Length;i++){
            int n=0;
            do{
                panel.Display(i,n/PageSize);
                if(panel.cells.Children.Count==0)return false;
                n+=panel.cells.Children.Count;
            }while(panel.next.IsEnabled);
            if(n!=items[i].Length)return false;
        }
        return true;
    }
}
