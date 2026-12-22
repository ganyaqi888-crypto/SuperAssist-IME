#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

internal static class PhoneClipboardWriter
{
    private const int Header=40, Limit=4_000_000;
    private const uint CfDib=8, GmemMoveable=0x0002;

    // CF_DIB starts with BITMAPINFOHEADER, without the BMP file header.
    internal static byte[] Encode(BitmapSource source,bool manual=false)
    {
        int width=source.PixelWidth,height=source.PixelHeight;
        long pitch=(width*3L+3)&~3L;
        if(width<=0 || height<=0 || pitch>((manual?100_000_000:Limit)-Header-1)/height)
            throw new InvalidDataException("截图超过 Windows 历史大小限制。");
        int stride=(int)pitch;
        var dib=new byte[Header+stride*height];
        BinaryPrimitives.WriteInt32LittleEndian(dib,Header);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4),width);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8),height); // bottom-up BI_RGB for Win32, WPF and history
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12),1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14),24);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(20),stride*height);
        if(source.Format!=PixelFormats.Bgr24)
            source=new FormatConvertedBitmap(source,PixelFormats.Bgr24,null,0);
        source.CopyPixels(dib,stride,Header);
        var line=new byte[stride];
        for(int i=0;i<height/2;i++){
            var top=dib.AsSpan(Header+i*stride,stride);
            var bottom=dib.AsSpan(Header+(height-1-i)*stride,stride);
            top.CopyTo(line);
            bottom.CopyTo(top);
            line.AsSpan().CopyTo(bottom);
        }
        return dib;
    }

    internal static bool CanReplace(uint current,uint expected,uint lastOwn,bool empty,bool marked,bool allowReplace=false) =>
        current!=0 && current==expected && (empty || allowReplace || (marked && lastOwn!=0 && current==lastOwn));

    // Preallocate before opening. Publish the image last so even a partial write
    // cannot expose a bitmap without its no-roaming and no-echo markers.
    internal static bool TryWrite(IntPtr owner,byte[] dib,uint expected,uint lastOwn,out uint written,bool allowReplace=false,bool manual=false)
    {
        written=0;
        if(owner==IntPtr.Zero || expected==0 || dib.Length<=Header || dib.Length>=(manual?100_000_000:Limit))return false;
        uint marker=RegisterClipboardFormat("SuperAssist.Library");
        uint history=RegisterClipboardFormat("CanIncludeInClipboardHistory");
        uint roaming=RegisterClipboardFormat("CanUploadToCloudClipboard");
        if(marker==0 || history==0 || roaming==0)return false;
        uint excluded=allowReplace?RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"):0;
        if(allowReplace && excluded==0)return false;
        (uint Format,byte[] Data)[] formats=[(marker,[1,0,0,0]),(roaming,[0,0,0,0]),(history,[1,0,0,0]),(CfDib,dib)];
        var handles=new IntPtr[formats.Length];
        try
        {
            for(int i=0;i<formats.Length;i++)
            {
                var data=formats[i].Data;
                var handle=handles[i]=GlobalAlloc(GmemMoveable,(nuint)data.Length);
                if(handle==IntPtr.Zero)return false;
                var p=GlobalLock(handle);
                if(p==IntPtr.Zero)return false;
                try{Marshal.Copy(data,0,p,data.Length);}
                finally{GlobalUnlock(handle);}
            }
            if(!OpenClipboard(owner))return false;
            uint sequence;
            bool closed;
            try
            {
                bool empty=CountClipboardFormats()==0;
                if(empty && Marshal.GetLastPInvokeError()!=0)return false;
                bool marked=!empty && IsClipboardFormatAvailable(marker);
                uint current=GetClipboardSequenceNumber();
                if(!CanReplace(current,expected,lastOwn,empty,marked,allowReplace))return false;
                // Do not read another app's flags. Respect either opt-out format
                // conservatively, except for the flags on our own last bitmap.
                if(!manual && allowReplace && !empty && !(marked && current==lastOwn) &&
                    (IsClipboardFormatAvailable(excluded) || IsClipboardFormatAvailable(history) ||
                     IsClipboardFormatAvailable(roaming)))return false;
                if(!EmptyClipboard())return false;
                for(int i=0;i<formats.Length;i++)
                {
                    if(SetClipboardData(formats[i].Format,handles[i])==IntPtr.Zero)
                    {
                        if(i>0)EmptyClipboard(); // discard only our partial metadata
                        return false;
                    }
                    handles[i]=IntPtr.Zero; // system owns this handle now
                }
                sequence=GetClipboardSequenceNumber();
            }
            finally{closed=CloseClipboard();}
            if(!closed || sequence==0)return false;
            written=sequence;
            return true;
        }
        finally
        {
            foreach(var handle in handles)if(handle!=IntPtr.Zero)GlobalFree(handle);
        }
    }

    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")]private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")]private static extern bool CloseClipboard();
    [DllImport("user32.dll",SetLastError=true)]private static extern int CountClipboardFormats();
    [DllImport("user32.dll")]private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")]private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")]private static extern bool EmptyClipboard();
    [DllImport("user32.dll")]private static extern IntPtr SetClipboardData(uint format,IntPtr data);
    [DllImport("kernel32.dll")]private static extern IntPtr GlobalAlloc(uint flags,nuint bytes);
    [DllImport("kernel32.dll")]private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")]private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("kernel32.dll")]private static extern IntPtr GlobalFree(IntPtr handle);
}
