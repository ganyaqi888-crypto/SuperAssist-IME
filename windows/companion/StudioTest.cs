using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

// Isolated STA smoke test. Never show windows, pair devices or load a user's drafts.
internal static class StudioTest
{
    internal static int Check()
    {
        try
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var preview=Environment.GetEnvironmentVariable("SUPERASSIST_PREVIEW")=="1";
            string temp=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
            if(preview)Directory.CreateDirectory(temp);
            using var translator=new TranslationPanel(Path.Combine(AppContext.BaseDirectory,"models"),Path.Combine(temp,"test.dat"));
            using var voice=new VoicePanel();
            using var ink=new HandwritingPanel();
            ink.SetTarget(true,true);
            using var library=new LibraryPanel(true);
            using var clip=new ClipboardPanel(true);
            using var scan=new ScanPanel();
            using var bar=new FloatingBar(_=>{},true);
            var prefs=new InputOptions(temp);
            var tabs=new TabControl{BorderThickness=new Thickness(0),Padding=new Thickness(6,12,6,6),Margin=new Thickness(11)};
            tabs.Items.Add(new TabItem{Header="输入与学习",Content=prefs});
            tabs.Items.Add(new TabItem{Header="悬浮工具栏",Content=new BarEditor(bar)});
            tabs.Items.Add(new TabItem{Header="帮助与隐私"});
            void CheckPanel(string id,string name,string glyph,string caption,UIElement element,int width,int height)
            {
                var window=new Window();
                var root=Studio.Frame(window,name,glyph,caption,element,width,height);
                TextElement.SetFontFamily(root,window.FontFamily);
                TextElement.SetFontSize(root,window.FontSize);
                TextElement.SetForeground(root,window.Foreground);
                foreach(int size in new[]{405,480,width,920,width})
                {
                    var bounds=new Size(size-16,size==width?height-40:430);
                    root.Measure(bounds);root.Arrange(new Rect(bounds));root.UpdateLayout();
                    if(root.ActualWidth>bounds.Width+1||element.RenderSize.Width<=0||element.RenderSize.Height<=0)
                        throw new InvalidOperationException("Panel layout "+id);
                }
                if(preview)
                {
                    var image=new RenderTargetBitmap(width-16,height-40,96,96,PixelFormats.Pbgra32);
                    image.Render(root);
                    var codec=new PngBitmapEncoder();
                    codec.Frames.Add(BitmapFrame.Create(image));
                    using var file=File.Open(Path.Combine(temp,id+".png"),FileMode.CreateNew,FileAccess.Write);
                    codec.Save(file);
                }
                window.Close();
            }
            CheckPanel("translate","翻译","\uE8C1","离线中英互译  /  AI 多语言校译",translator,410,430);
            CheckPanel("clip","剪贴板","\uE77F","本次会话的文字记录  ·  双击复制",clip,364,360);
            CheckPanel("library","资料库","\uE8B7","常用话术、图片、视频与文件",library,405,420);
            CheckPanel("voice","语音听写","\uE720","本机实时识别  ·  单次最长 5 分钟",voice,570,495);
            CheckPanel("ocr","图片识字","\uE722","提取图片文字，支持转到翻译",scan,620,560);
            CheckPanel("ink","鼠标手写","\uEDC6","本机识别  ·  选择候选后可继续书写",Studio.InkHost(ink,new TextBlock{Text="点「上屏」写入原输入框。切换后请重开手写。",TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(14,2,8,4)}),370,422);
            CheckPanel("settings","输入法设置","\uE713","超级助手输入法  ·  SuperAssist IME",tabs,718,630);
            if(preview)Console.WriteLine(temp);
            return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 9;}
    }
}
