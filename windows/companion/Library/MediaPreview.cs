using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

public sealed partial class LibraryPanel
{
    private readonly DockPanel media=new(){Visibility=Visibility.Collapsed};
    private MediaElement? player;
    private void HidePreview()
    {
        CloseReader();
        preview.Clear();
        preview.Visibility=Visibility.Collapsed;
        var old=player;
        player=null;
        old?.Close();
        media.Children.Clear();
        media.Visibility=Visibility.Collapsed;
    }
    private void PreviewMedia(LibraryStore active,LibraryItem item)
    {
        BitmapSource? picture=null;
        Uri? video=null;
        _=Run(async ct=>{
            string path=await Local(active,item,ct);
            ct.ThrowIfCancellationRequested();
            if(item.Kind=="image")picture=MediaPreview.Picture(path);
            else video=MediaPreview.Video(path);
        },false,()=>{
            if(disposed||!IsVisible||items.SelectedItem is not LibraryItem selected||selected.Revision!=item.Revision)return;
            media.Visibility=Visibility.Visible;
            if(picture!=null)
            {
                DockTo(media,Row(Button("关闭预览",HidePreview),Note($"{picture.PixelWidth} × {picture.PixelHeight} · 预览尺寸")),Dock.Top);
                media.Children.Add(new Image{Source=picture,Stretch=Stretch.Uniform});
                status.Text="图片预览仅显示首帧。复制或另存保留原始文件。";
                return;
            }
            var current=new MediaElement{Stretch=Stretch.Uniform,IsMuted=true,LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Close};
            player=current;
            var mute=new CheckBox{Content="静音",IsChecked=true};
            mute.Click+=(_,_)=>current.IsMuted=mute.IsChecked==true;
            current.MediaFailed+=(_,_)=>{
                if(player!=current)return;
                HidePreview();
                status.Text="视频无法播放，请检查本机解码器或另存原件。";
            };
            current.MediaEnded+=(_,_)=>{if(current==player)current.Stop();};
            DockTo(media,Row(Button("关闭预览",HidePreview),Button("播放",()=>current.Play()),Button("暂停",()=>current.Pause()),mute),Dock.Top);
            media.Children.Add(current);
            status.Text="视频默认静音。切换条目或离开面板后停止播放。";
            current.Source=video;
            current.Play();
        });
    }
}
