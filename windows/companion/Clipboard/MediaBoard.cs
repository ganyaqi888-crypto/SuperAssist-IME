using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Collections.Generic;

namespace SuperAssist;
public sealed partial class ClipboardPanel
{
    sealed record Entry(string[] Paths,BitmapSource? Image,string? Html,string? Text)
    {
        public long Cost=>(long)(Image?.PixelWidth??0)*(Image?.PixelHeight??0)*4+2L*((Html?.Length??0)+(Text?.Length??0));
    }
    readonly List<Entry> mediaItems=new();
    readonly DockPanel mediaBoard=new(){Visibility=Visibility.Collapsed};
    MediaElement? movie;
    internal void StressBoard(){
        if(!demo)throw new InvalidOperationException();
        for(int i=0;i<2000;i++)RememberMedia(["C:/test/"+i+".mp4"],null,null,null);
        if(mediaItems.Count!=32||!mediaItems[0].Paths[0].EndsWith("1999.mp4"))throw new InvalidDataException();
        for(int i=0;i<20;i++){ShowMedia(true);ShowMedia(false);}
        ClearMedia();
    }
    void ClearMedia(){mediaItems.Clear();ShowMedia(false);}
    void RememberMedia(string[] paths,BitmapSource? bitmap,string? html,string? plain){
        mediaItems.Insert(0,new(paths,bitmap,html,plain));
        while(mediaItems.Count>32||mediaItems.Sum(x=>x.Cost)>96000000)mediaItems.RemoveAt(mediaItems.Count-1);
        if(mediaBoard.IsVisible&&movie==null)ShowMedia(true);
    }
    void ShowMedia(bool show){
        movie?.Close();movie=null;mediaBoard.Children.Clear();
        mediaBoard.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        if(!show)return;
        mediaBoard.SetResourceReference(BackgroundProperty,"Surface");
        var toolbar=Row(ButtonFor(localHistory?"停止本机记录":"开启本机记录",()=>{SetLocalHistory(!localHistory);ShowMedia(true);}),
            ButtonFor("清空附件历史",()=>{mediaItems.Clear();ShowMedia(true);}));
        DockPanel.SetDock(toolbar,Dock.Top);mediaBoard.Children.Add(toolbar);
        var list=new StackPanel();mediaBoard.Children.Add(new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        list.Children.Add(new TextBlock{Text="本次会话 · 文件保留原路径 · 网盘同步另设",FontSize=12,Margin=new Thickness(4)});
        foreach(var entry in mediaItems){
            var file=entry.Paths.FirstOrDefault();
            string label=file==null?entry.Image!=null?"截图":"图文":Path.GetFileName(file)+(entry.Paths.Length>1?$" 等 {entry.Paths.Length} 项":"");
            list.Children.Add(new TextBlock{Text=label,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(4)});
            if(entry.Image!=null)list.Children.Add(new Image{Source=entry.Image,Stretch=Stretch.Uniform,MaxHeight=145});
            if(entry.Text!=null)list.Children.Add(new TextBlock{Text=entry.Text,TextWrapping=TextWrapping.Wrap,MaxHeight=52});
            list.Children.Add(Row(ButtonFor("复制",()=>RestoreEntry(entry)),ButtonFor("预览",()=>ViewEntry(entry)),ButtonFor("删除",()=>{mediaItems.Remove(entry);ShowMedia(true);})));
        }
    }
    void RestoreEntry(Entry e){
        try{
            var data=new DataObject();data.SetData("SuperAssist.Library",1);
            if(e.Image!=null)data.SetImage(e.Image);
            if(e.Html!=null){data.SetData(DataFormats.Html,e.Html);if(e.Text!=null)data.SetText(e.Text);}
            if(e.Paths.Length>0)data.SetData(DataFormats.FileDrop,e.Paths);
            Clipboard.SetDataObject(data,true);Notice="已复制";
        }catch{Notice="剪贴板忙，请重试";}
    }
    async void ViewEntry(Entry e){
        mediaBoard.Children.Clear();
        var back=ButtonFor("返回",()=>ShowMedia(true));DockPanel.SetDock(back,Dock.Top);mediaBoard.Children.Add(back);
        var file=e.Paths.FirstOrDefault();
        try{
            if(file!=null){
                if(!Path.IsPathFullyQualified(file)||file.StartsWith(@"\\")||!File.Exists(file)||File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
                if(Path.GetExtension(file).ToLowerInvariant() is ".mp4" or ".mov" or ".avi"){
                    var v=movie=new MediaElement{Stretch=Stretch.Uniform,LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Close,Source=MediaPreview.Video(file)};
                    var row=Row(ButtonFor("播放",v.Play),ButtonFor("暂停",v.Pause));DockPanel.SetDock(row,Dock.Bottom);mediaBoard.Children.Add(row);
                    mediaBoard.Children.Add(v);v.Play();return;
                }
                var picture=await System.Threading.Tasks.Task.Run(()=>MediaPreview.Picture(file));
                if(mediaBoard.Children.Contains(back))mediaBoard.Children.Add(new Image{Source=picture,Stretch=Stretch.Uniform});
            }else if(e.Image!=null)mediaBoard.Children.Add(new Image{Source=e.Image,Stretch=Stretch.Uniform});
            else mediaBoard.Children.Add(new TextBox{Text=e.Text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        }catch{if(mediaBoard.Children.Contains(back))mediaBoard.Children.Add(new TextBlock{Text="无法直接预览，可返回复制文件。"});}
    }
}