using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

internal static class MediaPreview
{
    // Hand the OS decoder only a validated local blob. No URLs, playlists,
    // downloaded filenames as paths, shell associations or Office handlers.
    internal static Uri Video(string path)
    {
        var uri=new Uri(Path.GetFullPath(path),UriKind.Absolute);
        if(!uri.IsFile||uri.IsUnc)throw new InvalidDataException("请先将视频存到本机。");
        Span<byte> signature=stackalloc byte[12];
        using var file=File.OpenRead(path);
        if(file.Length<signature.Length)throw new InvalidDataException("视频文件不完整。");
        file.ReadExactly(signature);
        if(signature[4..8].SequenceEqual("ftyp"u8)||
            signature[..4].SequenceEqual("RIFF"u8)&&signature[8..].SequenceEqual("AVI "u8)||
            signature[..4].SequenceEqual(new byte[]{0x1a,0x45,0xdf,0xa3}))return uri;
        throw new InvalidDataException("仅预览常见的 MP4、MOV、AVI 和 MKV 视频，请另存其他文件。");
    }
    internal static BitmapSource Picture(string path,int edge=1440)
    {
        using var input=File.OpenRead(path);
        if(input.Length is <=0 or >33_554_432)throw new InvalidDataException("预览图片限 32 MiB，请另存原件。");
        try
        {
            var decoder=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
            var frame=decoder.Frames[0];
            int w=frame.PixelWidth,h=frame.PixelHeight;
            if(w<=0||h<=0||(long)w*h>32_000_000||w>20000||h>20000)
                throw new InvalidDataException("图片尺寸过大，已取消预览。");
            input.Position=0;
            var result=new BitmapImage();
            result.BeginInit();
            result.StreamSource=input;
            result.CacheOption=BitmapCacheOption.OnLoad;
            result.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
            if(w>=h)result.DecodePixelWidth=Math.Min(w,edge);
            else result.DecodePixelHeight=Math.Min(h,edge);
            result.EndInit();
            result.Freeze();
            return result;
        }
        catch(Exception e) when(e is NotSupportedException or FileFormatException or ArgumentException)
        {throw new InvalidDataException("图片格式损坏或本机缺少解码器，请另存原件。");}
    }
}
