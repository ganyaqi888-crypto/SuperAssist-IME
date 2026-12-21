using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace SuperAssist;

// The IME tells us only the current mode. No text, clipboard or keyboard hooks.
internal readonly record struct BarTarget(nint Window,uint Pid,uint Tid,nint Toolbar,nint Voice)
{
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern nint FindWindowEx(nint parent,nint after,string name,string? text);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern nint SendMessageTimeout(nint window,uint message,nuint command,nint arg,uint flags,uint ms,out nuint response);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern SafeWaitHandle OpenEvent(uint rights,bool inherit,string name);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(SafeWaitHandle handle,uint ms);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle h,out uint pid);
    internal bool Active=>Toolbar!=0 && Pid!=0 && Tid!=0;
    static bool State(uint pid,uint tid,string key)
    {
        using var handle=OpenEvent(0x100000,false,$@"Local\SuperAssist.{key}.1127.{pid}.{tid}");
        return !handle.IsInvalid && WaitForSingleObject(handle,0)==0;
    }
    public static BarTarget Poll(out int mode)
    {
        mode=0;
        nint win=GetForegroundWindow();
        if(win==0)return default;
        var tid=GetWindowThreadProcessId(win,out var pid);
        if(tid==0 || !State(pid,tid,"Focus"))return default;
        nint Endpoint(string name)
        {
            var h=FindWindowEx(-3,0,$"SuperAssist.{name}.1127.{tid}",null);
            return h!=0 && GetWindowThreadProcessId(h,out var owner)==tid && owner==pid ? h : 0;
        }
        mode=(State(pid,tid,"Tip")?1:0)|(State(pid,tid,"Punct")?2:0)|(State(pid,tid,"Wide")?4:0);
        return new(win,pid,tid,Endpoint("Toolbar"),Endpoint("Dictation"));
    }
    uint Request(nint h,uint msg,uint command)
    {
        if(h==0||!Active||this!=Poll(out _))return 0;
        return SendMessageTimeout(h,msg,command,Environment.ProcessId,0x23,350,out var value)!=0?(uint)value:0;
    }
    public int Toggle(uint command)
    {
        uint result=Request(Toolbar,0x8326,command);
        return (result&~7u)==0x180?(int)(result&7):-1;
    }
    public uint Probe()=>Request(Voice,0x8324,0);
    // One short-lived pipe, current user only. Validate the consumer *before*
    // writing UTF-16, and never retry a commit with an uncertain result.
    public async Task<bool> Commit(uint generation,string text,CancellationToken cancel)
    {
        if(generation==0||text.Length is 0 or >4096 || string.IsNullOrWhiteSpace(text) ||
           Probe()!=generation)return false;
        uint nonce=(uint)RandomNumberGenerator.GetInt32(1,int.MaxValue);
        var name=$"SuperAssist.Dictation.1127.{Pid}.{Tid}.{nonce}";
        using var stream=new NamedPipeServerStream(name,PipeDirection.Out,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,0,16384);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(750);
        var target=this;
        var wait=stream.WaitForConnectionAsync(limit.Token);
        var sent=Task.Run(()=>target.Request(target.Voice,0x8325,nonce),limit.Token);
        try
        {
            await wait.ConfigureAwait(false);
            if(!GetNamedPipeClientProcessId(stream.SafePipeHandle,out var client) || client!=Pid ||
               target!=Poll(out _))return false;
            var frame=new byte[8+text.Length*2];
            try
            {
                BitConverter.TryWriteBytes(frame.AsSpan(),generation);
                BitConverter.TryWriteBytes(frame.AsSpan(4),frame.Length-8);
                Encoding.Unicode.GetBytes(text,frame.AsSpan(8));
                await stream.WriteAsync(frame,limit.Token).ConfigureAwait(false);
                return await sent.ConfigureAwait(false)==1;
            }
            finally{CryptographicOperations.ZeroMemory(frame);}
        }
        finally{limit.Cancel();}
    }
}
