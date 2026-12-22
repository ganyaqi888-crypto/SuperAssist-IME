#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

public sealed partial class ClipboardPanel
{
    readonly List<Entry> mediaItems=[];
    readonly DockPanel mediaBoard=new(){Visibility=Visibility.Collapsed};
    MediaElement? movie;
    CancellationTokenSource? copying,viewing;

    internal void StressBoard(){
        if(!demo)throw new InvalidOperationException();
        for(int i=0;i<2000;i++)RememberMedia(["C:/test/"+i+".mp4"],null,null,null);
        if(mediaItems.Count!=32 || history.Items.Count!=32 || !mediaItems[0].Paths[0].EndsWith("1999.mp4"))
            throw new InvalidDataException();
        for(int i=0;i<20;i++){sourceFilter.SelectedIndex=(int)Feed.Video;sourceFilter.SelectedIndex=(int)Feed.All;}
        ClearMedia();
    }
    void ClearMedia(){mediaItems.Clear();CloseMedia();DisplayHistory();}
    void RememberMedia(string[] paths,BitmapSource? bitmap,string? html,string? plain){
        var entry=new Entry(paths,bitmap,html,plain,ClipText.Now);
        if(paths.Length!=0)mediaItems.RemoveAll(e=>e.Paths.SequenceEqual(paths,StringComparer.OrdinalIgnoreCase));
        else if(bitmap==null)mediaItems.RemoveAll(e=>e.Html!=null && e.Text==plain);
        mediaItems.Insert(0,entry);
        while(mediaItems.Count>32 || mediaItems.Sum(x=>x.Cost)>96000000)mediaItems.RemoveAt(mediaItems.Count-1);
        DisplayHistory();
        if(bitmap!=null)_=IdentifyMedia();
    }
    static bool CanReadLocal(string path)=>Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\",StringComparison.Ordinal) &&
        File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private void CancelCopy(){copying?.Cancel();copying=null;}
    private async void CopyRow(TimelineRow row,bool asFile=false)
    {
        if(demo || disposed)return;
        CancelCopy();
        phoneGate?.Invalidate(ClipText.Now);
        if(row.Record is {} record){
            Notice=TryCopy(record.Clip.Text)?"已复制。":"剪贴板被占用，请稍后重试。";
            return;
        }
        using var request=copying=CancellationTokenSource.CreateLinkedTokenSource(boardLifetime.Token);
        var ct=request.Token;
        var expected=GetClipboardSequenceNumber();
        try{
            Notice="正在复制…";
            byte[]? bitmap=null;
            var data=new DataObject();
            data.SetData("SuperAssist.Library",new MemoryStream([1,0,0,0]),false);
            if(row.Media is {Paths.Length:1,ContentHash:not null} && archiveRows.FirstOrDefault(x=>x.Key==row.Key) is {} stored){
                row=stored;
                asFile=true;
            }
            if(row.Media is {} entry){
                if(entry.Image!=null)data.SetImage(entry.Image);
                if(entry.Html!=null){data.SetData(DataFormats.Html,entry.Html);if(entry.Text!=null)data.SetText(entry.Text);}
                if(entry.Paths.Length>0){
                    if(!await Task.Run(()=>entry.Paths.All(p=>File.Exists(p) || Directory.Exists(p)),ct)){
                        Notice="原文件已移动或无法访问。";return;
                    }
                    data.SetData(DataFormats.FileDrop,entry.Paths);
                }
            }else if(row.Attachment is {} item){
                if(item.Kind=="text"){
                    if(!await IsCurrent(item,ct))throw new InvalidDataException();
                    data.SetText(item.Text);
                }else{
                    string source=await ResolveAttachment(item,ct);
                    if(item.Kind=="image" && !asFile){
                        try{
                            bitmap=await Task.Run(()=>PhoneClipboardWriter.Encode(MediaPreview.Picture(source,20000),true),ct);
                        }catch(Exception) when(!ct.IsCancellationRequested){asFile=true;}
                    }
                    if(item.Kind!="image" || asFile){
                        var output=await Task.Run(()=>{
                            var folder=Directory.CreateDirectory(Path.Combine(DavAccount.Home,"exports",item.Hash));
                            var path=Path.Combine(folder.FullName,item.SafeName());
                            ct.ThrowIfCancellationRequested();
                            File.Copy(source,path,true);
                            return path;
                        },ct);
                        data.SetFileDropList(new(){output});
                    }
                    if(!await IsCurrent(item,ct))throw new InvalidDataException();
                }
            }else return;
            ct.ThrowIfCancellationRequested();
            if(expected!=GetClipboardSequenceNumber()){
                Notice="剪贴板已变化，保留了你新复制的内容。";return;
            }
            if(bitmap!=null){
                var owner=System.Windows.Interop.HwndSource.FromVisual(this) as System.Windows.Interop.HwndSource;
                if(owner==null){Notice="复制窗口尚未就绪。";return;}
                for(int attempt=0;;attempt++){
                    ct.ThrowIfCancellationRequested();
                    if(PhoneClipboardWriter.TryWrite(owner.Handle,bitmap,expected,0,out var written,true,true)){
                        sequence=written;
                        InvalidateOutbound();
                        Notice=bitmap.Length>=4000000?"已复制原图，过大时 Win+V 可能不收录。":"已复制图片，可按 Ctrl+V 粘贴。";
                        return;
                    }
                    if(expected!=GetClipboardSequenceNumber()){Notice="剪贴板已变化，已保留新内容。";return;}
                    if(attempt==4){Notice="剪贴板被占用，请重试。";return;}
                    await Task.Delay(40,ct);
                }
            }
            Clipboard.SetDataObject(data,true);
            InvalidateOutbound();
            Notice=asFile?"已按文件复制。":"已复制。";
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(IOException){if(!ct.IsCancellationRequested)Notice="附件未就绪，请在「管理附件」中同步后重试。";}
        catch(Exception){if(!ct.IsCancellationRequested)Notice="复制未完成，请检查附件或稍后重试。";}
        finally{if(copying==request)copying=null;}
    }

    private void CloseMedia()
    {
        viewing?.Cancel();viewing=null;
        movie?.Close();movie=null;mediaBoard.Children.Clear();
        if(mediaBoard.Visibility!=Visibility.Visible)return;
        mediaBoard.Visibility=Visibility.Collapsed;
        main.Visibility=Visibility.Visible;
    }
    private async void ViewSelection()
    {
        if(demo || disposed || !history.IsEnabled || history.SelectedItem is not TimelineRow row)return;
        CloseMedia();
        using var request=viewing=CancellationTokenSource.CreateLinkedTokenSource(boardLifetime.Token);
        var ct=request.Token;
        main.Visibility=Visibility.Collapsed;
        mediaBoard.Visibility=Visibility.Visible;
        var back=ButtonFor("返回",CloseMedia);
        var toolbar=Row(back,ButtonFor("复制",()=>CopyRow(row),"primary"));
        DockPanel.SetDock(toolbar,Dock.Top);mediaBoard.Children.Add(toolbar);
        var body=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch,Content=Hint("正在读取…")};
        mediaBoard.Children.Add(body);
        back.Focus();
        try{
            string? file=row.Media?.Paths.FirstOrDefault();
            if(row.Kind==Feed.Text){
                body.Content=new TextBox{Text=row.Title,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};return;
            }
            if(row.Media?.Image is {} bitmap){body.Content=new Image{Source=bitmap,Stretch=Stretch.Uniform};return;}
            if(row.Kind==Feed.File){
                body.Content=Label(row.Media==null?row.Title:string.Join(Environment.NewLine,row.Media.Paths.Take(10)));return;
            }
            if(row.Attachment is {} item)file=await ResolveAttachment(item,ct);
            if(file==null || !CanReadLocal(file))throw new IOException();
            ct.ThrowIfCancellationRequested();
            if(row.Kind==Feed.Video){
                var v=movie=new MediaElement{IsMuted=true,Stretch=Stretch.Uniform,LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Close,Source=MediaPreview.Video(file)};
                v.MediaFailed+=(_,_)=>{if(movie==v)body.Content=Hint("视频无法播放，可复制原文件。");};
                toolbar.Children.Add(ButtonFor("播放",v.Play));toolbar.Children.Add(ButtonFor("暂停",v.Pause));
                body.Content=v;v.Play();return;
            }
            var picture=await Task.Run(()=>MediaPreview.Picture(file),ct);
            if(!ct.IsCancellationRequested)body.Content=new Image{Source=picture,Stretch=Stretch.Uniform};
        }catch(Exception){if(!ct.IsCancellationRequested)body.Content=Hint("无法直接预览。可复制原文件，或在「管理附件」中同步后重试。");}
        finally{if(viewing==request)viewing=null;}
    }
}
