using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SuperAssist;

// Only synthetic/demo panels. Do not show an HWND or access account and clipboard services.
internal static class CardLayouts
{
    // Drive only local layout handlers. In demo mode the real event handlers are disconnected.
    private const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
    private static void Invoke(UserControl card,string method,params object[] values)=>
        card.GetType().GetMethod(method,Private)!.Invoke(card,values);

    private static IEnumerable<FrameworkElement> Walk(DependencyObject root)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is FrameworkElement e)
            {
                if(e.Visibility!=Visibility.Visible)continue;
                yield return e;
            }
            foreach(var nested in Walk(child))yield return nested;
        }
    }

    private static void Check(UserControl card,string name,int width,int height)
    {
        if(card.Content is ScrollViewer)throw new InvalidDataException(name+" has page scrolling");
        card.FontFamily=new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI");
        card.FontSize=14;
        card.Background=SystemColors.WindowBrush;
        foreach(var bounds in new[]{new Size(width,height),new Size(740,610),new Size(width,height)})
        {
            card.Measure(bounds);
            card.Arrange(new Rect(bounds));
            card.UpdateLayout();
            foreach(var element in Walk(card).Where(e=>e is Button or ComboBox or PasswordBox or TextBox))
            {
                var p=element.TranslatePoint(new Point(),card);
                if(element.ActualWidth<20 || element.ActualHeight<20 || p.X< -1 || p.Y< -1 ||
                   p.X+element.ActualWidth>bounds.Width+1 || p.Y+element.ActualHeight>bounds.Height+1)
                    throw new InvalidDataException($"{name} {element} {p} {element.RenderSize} outside {bounds}");
            }
        }
        if(Environment.GetEnvironmentVariable("SUPERASSIST_PREVIEW")=="1")
        {
            var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            image.Render(card);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var file=File.Create(Path.Combine(AppContext.BaseDirectory,name+".png"));
            png.Save(file);
        }
        Console.WriteLine($"{name} {width}x{height} OK");
    }

    [STAThread]
    public static int Main()
    {
        try
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            if(!SystemParameters.HighContrast)
                app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/CardLayouts;component/Studio.xaml",UriKind.Relative)});
            using var clip=new ClipboardPanel(true);
            using var library=new LibraryPanel(true);
            using var translation=new TranslationPanel(AppContext.BaseDirectory,Path.Combine(Path.GetTempPath(),Path.GetRandomFileName()));
            Check(clip,"clipboard",324,260);
            for(int i=0;i<12;i++)
                Invoke(clip,"Remember",ClipText.Create($"示例文字 {i} · 请确认产品型号与数量。",ClipText.Now)!);
            Check(clip,"history",324,260);
            Check(library,"library",365,320);
            library.ShowAttachments();
            Check(library,"attachments",365,320);
            var pdf=LibraryItem.New("file","示例附件") with {Filename="示例附件.pdf",Hash=new string('a',64),Bytes=1024};
            typeof(LibraryPanel).GetField("heads",Private)!.SetValue(library,new[]{pdf});
            Invoke(library,"Groups");
            Walk(library).OfType<ListBox>().Single().SelectedIndex=0;
            Invoke(library,"UpdateSelection");
            Check(library,"pdf",365,320);
            library.ShowLibrary();
            Invoke(library,"OpenEditor",false,false);
            Check(library,"editor",365,320);
            Check(translation,"translation",370,330);
            translation.ConfigureAi();
            Check(translation,"configuration",370,330);
            Walk(translation).OfType<Button>().Single(b=>Equals(b.Content,"返回翻译")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(translation,"ai",370,330);
            var corrected=(TextBlock)typeof(TranslationPanel).GetField("corrected",Private)!.GetValue(translation)!;
            corrected.Text="AI 校对后  请确认产品型号、交货时间与报价。\n第二行\n第三行";
            corrected.Visibility=Visibility.Visible;
            Invoke(translation,"Show","请核对运费、税费、订单和付款条件，已暂停一键复制，请人工核对。",true);
            Check(translation,"review",370,330);
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
