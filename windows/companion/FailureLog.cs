using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace SuperAssist;

internal static class FailureLog
{
    // Keep method names only. Exception messages and file paths may contain private content.
    internal static void Record(string phase,Exception error)
    {
        try{
            var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SuperAssist","Diagnostics");
            Directory.CreateDirectory(dir);
            var path=Path.Combine(dir,"desktop.log");
            if(File.Exists(path)&&new FileInfo(path).Length>262144)File.Move(path,path+".previous",true);
            var line=new StringBuilder().AppendLine($"{DateTimeOffset.Now:O} {typeof(DesktopApp).Assembly.GetName().Version} {phase} pid={Environment.ProcessId}");
            for(int i=0;i<4 && error!=null;i++,error=error.InnerException!){
                line.AppendLine($"{error.GetType().FullName} {error.HResult:X8}");
                var frames=new StackTrace(error,false);
                for(int j=0;j<Math.Min(frames.FrameCount,32);j++){
                    var method=frames.GetFrame(j)?.GetMethod();
                    line.AppendLine($"  {method?.DeclaringType?.FullName}.{method?.Name}");
                }
            }
            File.AppendAllText(path,line.ToString());
        }catch(Exception){ /* Never hide the original failure. */ }
    }
}
