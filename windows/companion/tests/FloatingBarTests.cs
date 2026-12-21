using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

// Off-screen STA only. Project excludes this folder from production builds.
internal static class FloatingBarTests
{
    [STAThread]
    public static int Main(string[] args)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        Appearance.Init(true);
        if(!FloatingBar.Check())throw new InvalidOperationException("Floating bar actions");
        using var bar=new FloatingBar(_=>throw new InvalidOperationException("Unexpected action"),true);
        var panel=(Border)bar.Content;
        int count=0;
        foreach(int mode in new[]{1,2})
        foreach(bool localNight in new[]{false,true})
        foreach(int size in new[]{28,34,42})
        foreach(double scale in new[]{1,1.25,1.5,1.75,2}){
            Appearance.Set(mode,false);
            bar.Apply(new BarLayout{Size=size,Dark=localNight});
            VisualTreeHelper.SetRootDpi(panel,new DpiScale(scale,scale));
            panel.Measure(new Size(1200,400));
            var bounds=panel.DesiredSize;
            panel.Arrange(new Rect(bounds));panel.UpdateLayout();
            if(bounds.Width<=0 || bounds.Height>size+13)throw new InvalidOperationException("Toolbar size");
            foreach(var b in ((WrapPanel)panel.Child).Children.OfType<Button>()){
                var position=b.TranslatePoint(new Point(0,0),panel);
                if(string.IsNullOrEmpty(AutomationProperties.GetName(b)) || b.Focusable ||
                   position.X<0 || position.Y<0 || position.X+b.ActualWidth>bounds.Width+1 ||
                   position.Y+b.ActualHeight>bounds.Height+1)throw new InvalidOperationException("Button placement");
            }
            var pixels=new RenderTargetBitmap((int)Math.Ceiling(bounds.Width*scale),(int)Math.Ceiling(bounds.Height*scale),
                96*scale,96*scale,PixelFormats.Pbgra32);
            pixels.Render(panel);
            if(args.Length==1 && scale is 1 or 1.5 && size==34){
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(pixels));
                using var stream=File.Create(Path.Combine(args[0],$"toolbar-{mode}-{localNight}-{scale*100}.png"));
                encoder.Save(stream);
            }
            ++count;
        }
        Console.WriteLine($"PASS {count} floating toolbar renders plus folding and tool activation");
        return 0;
    }
}
