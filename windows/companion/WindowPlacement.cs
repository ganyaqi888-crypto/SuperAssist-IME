using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Screen=System.Windows.Forms.Screen;

namespace SuperAssist;

internal static class WindowPlacement
{
    internal record Placement(string Monitor,double X,double Y,double Width,double Height);
    [StructLayout(LayoutKind.Sequential)]struct Bounds {public int L,T,R,B;}
    [DllImport("user32.dll")]static extern bool GetWindowRect(nint hwnd,out Bounds b);
    [DllImport("user32.dll")]static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")]static extern nint MonitorFromPoint(System.Drawing.Point pt,uint flags);
    [DllImport("shcore.dll")]static extern int GetDpiForMonitor(nint monitor,int kind,out uint x,out uint y);
    static double Scale(Screen display)
    {
        var a=display.WorkingArea;
        if(OperatingSystem.IsWindowsVersionAtLeast(6,3)&&GetDpiForMonitor(MonitorFromPoint(new(a.Left+1,a.Top+1),2),0,out uint dpi,out _)==0&&dpi is >=48 and <=768)return dpi/96.0;
        return 1;
    }
    internal static System.Drawing.Rectangle Fit(Placement pos,System.Drawing.Rectangle area,double scale,double minW,double minH)
    {
        int w=Math.Clamp((int)Math.Round(Math.Max(minW,pos.Width)*scale),1,area.Width);
        int h=Math.Clamp((int)Math.Round(Math.Max(minH,pos.Height)*scale),1,area.Height);
        return new(area.Left+(int)Math.Round(Math.Clamp(pos.X,0,1)*(area.Width-w)),
            area.Top+(int)Math.Round(Math.Clamp(pos.Y,0,1)*(area.Height-h)),w,h);
    }
    internal static void Bind(Window win,string id)
    {
        if(Appearance.Testing)return;
        string file=Path.Combine(Appearance.Home,"windows",id+".json");
        Placement? saved=null;
        try{
            if(File.Exists(file)&&new FileInfo(file).Length<2048){
                var p=JsonSerializer.Deserialize<Placement>(File.ReadAllBytes(file));
                if(p is {Width:>=240 and <=16000,Height:>=200 and <=16000,Monitor.Length:>0})saved=p;
            }
        }catch(Exception){}
        if(saved!=null)win.WindowStartupLocation=WindowStartupLocation.Manual;
        double minW=win.MinWidth,minH=win.MinHeight;
        var clock=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(420)};
        void Store(){
            clock.Stop();
            var h=new WindowInteropHelper(win).Handle;
            if(win.WindowState!=WindowState.Normal||h==0||!GetWindowRect(h,out var b)||b.R<=b.L||b.B<=b.T)return;
            var display=Screen.FromHandle(h);
            var area=display.WorkingArea;
            double x=(b.L-area.Left)/(double)Math.Max(1,area.Width-(b.R-b.L));
            double y=(b.T-area.Top)/(double)Math.Max(1,area.Height-(b.B-b.T));
            var scale=VisualTreeHelper.GetDpi(win).DpiScaleX;
            saved=new(display.DeviceName,Math.Clamp(x,0,1),Math.Clamp(y,0,1),(b.R-b.L)/scale,(b.B-b.T)/scale);
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file+".new",JsonSerializer.SerializeToUtf8Bytes(saved));
                File.Move(file+".new",file,true);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        void Restore(){
            var h=new WindowInteropHelper(win).Handle;
            if(h==0||win.WindowState!=WindowState.Normal)return;
            var display=Screen.AllScreens.FirstOrDefault(s=>s.DeviceName==saved?.Monitor)??Screen.FromHandle(h);
            var scale=Scale(display);
            win.MinWidth=Math.Min(minW,display.WorkingArea.Width/scale);
            win.MinHeight=Math.Min(minH,display.WorkingArea.Height/scale);
            var target=Fit(saved??new(display.DeviceName,.5,.5,win.Width,win.Height),display.WorkingArea,scale,minW,minH);
            SetWindowPos(h,0,target.X,target.Y,target.Width,target.Height,0x14);
        }
        void Queue(object? sender,EventArgs args){if(win.IsVisible){clock.Stop();clock.Start();}}
        void MonitorChanged(object? sender,EventArgs args){if(!win.Dispatcher.HasShutdownStarted)win.Dispatcher.InvokeAsync(Restore);}
        clock.Tick+=(_,_)=>Store();
        win.SourceInitialized+=(_,_)=>{Appearance.Caption(win);Restore();SystemEvents.DisplaySettingsChanged+=MonitorChanged;};
        win.LocationChanged+=Queue;win.SizeChanged+=Queue;
        win.IsVisibleChanged+=(_,_)=>{if(!win.IsVisible)Store();};
        win.Closed+=(_,_)=>{clock.Stop();SystemEvents.DisplaySettingsChanged-=MonitorChanged;};
    }
}
