using System;
using System.Runtime.InteropServices;
using System.Windows.Input;

namespace SuperAssist;

// Register on the non-activating toolbar HWND, including while hidden.
// Register the replacement first so a collision cannot discard a working binding.
internal sealed class ShotShortcut
{
    [DllImport("user32.dll", SetLastError=true)] static extern bool RegisterHotKey(nint hwnd,int id,uint mods,uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint hwnd,int id);
    const int First=0x5210;
    int bound;
    string current="";
    internal bool Matches(nint id)=>bound!=0 && id==bound;
    internal static string? Format(Key key,ModifierKeys mods)
    {
        if((mods&(ModifierKeys.Control|ModifierKeys.Alt))==0 || (mods&ModifierKeys.Windows)!=0)return null;
        int vk=KeyInterop.VirtualKeyFromKey(key);
        if(vk is not (>=65 and <=90 or >=48 and <=57 or >=112 and <=135))return null;
        return (mods.HasFlag(ModifierKeys.Control)?"Ctrl+":"")+(mods.HasFlag(ModifierKeys.Alt)?"Alt+":"")+
               (mods.HasFlag(ModifierKeys.Shift)?"Shift+":"")+(vk>=112?"F"+(vk-111):(char)vk+"");
    }
    internal static bool Parse(string value,out uint mods,out uint vk)
    {
        mods=0;vk=0;
        if(string.IsNullOrWhiteSpace(value)||value.Length>35)return false;
        foreach(var part in value.Split('+')){
            if(part=="Ctrl")mods|=2;
            else if(part=="Alt")mods|=1;
            else if(part=="Shift")mods|=4;
            else if(part.Length==1 && char.IsAsciiLetterOrDigit(part[0]))vk=part[0];
            else if(part.StartsWith('F') && uint.TryParse(part.AsSpan(1),out var f) && f is >=1 and <=24)vk=111+f;
            else return false;
        }
        return vk!=0 && Format(KeyInterop.KeyFromVirtualKey((int)vk),(ModifierKeys)mods)==value;
    }
    internal bool Bind(nint hwnd,string value)
    {
        if(current==value)return true;
        int next=0;
        if(value!=""){
            next=bound==First?First+1:First;
            if(!Parse(value,out uint mods,out uint key)||!RegisterHotKey(hwnd,next,mods|0x4000,key))return false;
        }
        if(bound!=0)UnregisterHotKey(hwnd,bound);
        bound=next;current=value;
        return true;
    }
}
