using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

public sealed partial class LibraryPanel
{
    private readonly ProgressBar progress=new(){Height=3,Visibility=Visibility.Collapsed};
    private readonly Button retry=new(){Content="重试",Tag="text",Visibility=Visibility.Collapsed};
    private void Loading(bool active)
    {
        progress.IsIndeterminate=active&&SystemParameters.ClientAreaAnimation;
        progress.Value=active?100:0;
        progress.Visibility=active?Visibility.Visible:Visibility.Collapsed;
        if(active)
        {
            retry.Visibility=Visibility.Collapsed;
            Tone(status,"Info");
        }
    }

    // Used only by the isolated desktop renderer, with no access to a real store.
    internal void PreviewState(string state)
    {
        if(!demo||disposed)return;
        ShowPage(home);
        Loading(false);
        cache.Clear();heads=[];
        cancel.Visibility=retry.Visibility=Visibility.Collapsed;
        status.Text="";
        if(state is "data" or "list" or "loading" or "error")
        {
            long time=new DateTimeOffset(2026,12,18,10,30,0,TimeSpan.Zero).ToUnixTimeMilliseconds();
            var image=LibraryItem.New("image","演示 · 配色研究") with{Filename="palette.png",Time=time};
            var art=new DrawingVisual();
            using(var dc=art.RenderOpen())
            {
                dc.DrawRectangle(Brushes.AliceBlue,null,new Rect(0,0,400,320));
                dc.DrawEllipse(Brushes.LightSteelBlue,null,new Point(95,227),155,155);
                dc.DrawEllipse(Brushes.CadetBlue,null,new Point(290,232),130,130);
                dc.DrawEllipse(Brushes.PapayaWhip,null,new Point(194,110),72,72);
                dc.DrawEllipse(Brushes.DarkSlateBlue,null,new Point(148,340),112,112);
            }
            var bitmap=new RenderTargetBitmap(400,320,96,96,PixelFormats.Pbgra32);
            bitmap.Render(art);bitmap.Freeze();
            RememberPreview(image,new(Image:bitmap));
            heads=[image,
                LibraryItem.New("text","演示 · 工作记录",text:"下周计划\n\n周一确认设计稿，周三整理样品，周五完成发货清单。") with{Time=time},
                LibraryItem.New("text","演示 · 常用话术",text:"您好，已收到您的留言。请告诉我需要的颜色和数量。") with{Time=time},
                LibraryItem.New("text","演示 · 笔记",text:"资料整理\n图片按主题归类，文档保留原件。") with{Time=time}];
            SetView(new ViewChoice(state=="list"),false);
        }
        Groups();UpdateConnection();
        if(state=="settings")ShowPage(syncSettings);
        if(state=="loading")
        {
            Loading(true);status.Text="演示 · 正在同步资料…";cancel.Visibility=Visibility.Visible;
        }
        if(state=="error")
        {
            Tone(status,"Danger");status.Text="演示 · 资料读取失败，请检查本机权限。";
            retry.Visibility=Visibility.Visible;
        }
    }
}
