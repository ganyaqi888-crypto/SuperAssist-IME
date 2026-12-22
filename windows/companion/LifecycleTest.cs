using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace SuperAssist;

internal static class LifecycleTest
{
    internal static int Run()
    {
        try{
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            Appearance.Init(true);
            var elapsed=Stopwatch.StartNew();
            using var proc=Process.GetCurrentProcess();
            using var bar=new FloatingBar(_=>{},true){Opacity=0,IsHitTestVisible=false,Topmost=false};
            bar.Show();
            var hwnd=new WindowInteropHelper(bar).Handle;
            int rounds=0;
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
            timer.Tick+=(_,_)=>{
                using(var host=new HwndSource(new HwndSourceParameters("Isolated IME"){ParentWindow=(IntPtr)(-3),WindowStyle=0})){
                    bar.RefreshTarget(new BarTarget(host.Handle,1,1,host.Handle,0),3);
                }
                if((rounds%10)==0){
                    bar.Close();
                    bar.Apply(new BarLayout{Enabled=false});
                    bar.RefreshTarget(default,0);
                    if(bar.IsVisible)throw new Exception("hide");
                    bar.Apply(new BarLayout{Enabled=true});
                }
                bar.RefreshTarget(default,0);
                if(!bar.IsVisible || new WindowInteropHelper(bar).Handle!=hwnd)throw new Exception("bar lost");
                rounds++;
                if(rounds%1000==0){
                    proc.Refresh();
                    Console.WriteLine($"cycles={rounds} elapsed={elapsed.Elapsed} handles={proc.HandleCount} privateMiB={proc.PrivateMemorySize64>>20}");
                }
                if(rounds>=10000 && elapsed.Elapsed.TotalMinutes>=10){
                    timer.Stop();
                    bar.Dispose();
                    bar.RefreshTarget(default,0);
                    bar.Dispose();
                    Console.WriteLine($"PASS cycles={rounds} close/hide/show={(rounds+9)/10} duration={elapsed.Elapsed}");
                    app.Shutdown();
                }
            };
            timer.Start();
            return app.Run();
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
