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
internal readonly record struct BarTarget(nint Window,uint Pid,uint Tid,nint Toolbar,nint Voice,nint Focus=0)
{
    [StructLayout(LayoutKind.Sequential)]
    struct GuiInfo
    {
        public uint Size,Flags;
        public nint Active,Focus,Capture,Menu,Move,Caret;
        public int Left,Top,Right,Bottom;
    }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread,ref GuiInfo info);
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
        var info=new GuiInfo{Size=(uint)Marshal.SizeOf<GuiInfo>()};
        return new(win,pid,tid,Endpoint("Toolbar"),Endpoint("Dictation"),
            GetGUIThreadInfo(tid,ref info)?info.Focus:0);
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
    const uint Capabilities=0x8327,BeginLive=0x8328,Preview=0x8329,FinishLive=0x832a,
        CancelLive=0x832b,Heartbeat=0x832c,LiveVersion=0x53410201;

    // A delivered zero is the old endpoint's DefWindowProc reply. A timeout,
    // an unknown version or a rejected start must never downgrade a session.
    internal (uint Token,bool Inline) BeginVoice()
    {
        uint token=Probe();
        if(token==0 || Focus==0 || this!=Poll(out _) ||
           SendMessageTimeout(Voice,Capabilities,0,Environment.ProcessId,0x23,350,out var version)==0)
            return default;
        if(version==0)return (token,false);
        if(version!=LiveVersion)return default;
        if(Request(Voice,BeginLive,token)==1)return (token,true);
        AbortVoice(token);
        return default;
    }
    internal void AbortVoice(uint token)
    {
        // Focus loss may have already detached this session. Address only
        // the original IME thread and generation, never a new foreground app.
        if(token!=0 && Voice!=0 && GetWindowThreadProcessId(Voice,out var owner)==Tid && owner==Pid)
            SendMessageTimeout(Voice,CancelLive,token,Environment.ProcessId,0x23,350,out _);
    }
    internal bool CheckVoice(uint token,bool inline)=>
        inline ? Request(Voice,Heartbeat,token)==1 : Probe()==token;
    internal Task<bool> UpdateVoice(uint token,string text,bool final,CancellationToken cancel)=>
        SendFrame(token,text,final?FinishLive:Preview,cancel);
    // One short-lived pipe, current user only. Validate the consumer *before*
    // writing UTF-16, and never retry a commit with an uncertain result.
    public Task<bool> Commit(uint generation,string text,CancellationToken cancel)=>
        SendFrame(generation,text,0x8325,cancel);
    async Task<bool> SendFrame(uint generation,string text,uint op,CancellationToken cancel)
    {
        if(cancel.IsCancellationRequested || generation==0||text.Length is 0 or >4096 ||
           string.IsNullOrWhiteSpace(text) || (op==0x8325 && Probe()!=generation))return false;
        uint nonce=(uint)RandomNumberGenerator.GetInt32(1,int.MaxValue);
        var name=$"SuperAssist.Dictation.1127.{Pid}.{Tid}.{nonce}";
        using var stream=new NamedPipeServerStream(name,PipeDirection.Out,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,0,16384);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(750);
        var target=this;
        var wait=stream.WaitForConnectionAsync(limit.Token);
        var sent=Task.Run(()=>target.Request(target.Voice,op,nonce),limit.Token);
        try
        {
            if(await Task.WhenAny(wait,sent).ConfigureAwait(false)==sent)return false;
            await wait.ConfigureAwait(false);
            if(!GetNamedPipeClientProcessId(stream.SafePipeHandle,out var client) || client!=Pid ||
               target!=Poll(out _))return false;
            var frame=new byte[8+text.Length*2];
            try
            {
                BitConverter.TryWriteBytes(frame.AsSpan(),generation);
                uint header=(uint)(frame.Length-8) | (op==0x8325?0u:op<<16);
                BitConverter.TryWriteBytes(frame.AsSpan(4),header);
                Encoding.Unicode.GetBytes(text,frame.AsSpan(8));
                limit.Token.ThrowIfCancellationRequested();
                await stream.WriteAsync(frame,limit.Token).ConfigureAwait(false);
                return await sent.ConfigureAwait(false)==1;
            }
            finally{CryptographicOperations.ZeroMemory(frame);}
        }
        finally{limit.Cancel();}
    }
}
