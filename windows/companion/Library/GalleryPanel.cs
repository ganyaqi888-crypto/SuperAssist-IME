using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SuperAssist;

// The same ListBox owns selection in both modes. Realize the viewport plus
// one row on each side; keep native item automation and pixel scrolling.
internal sealed class GalleryPanel : VirtualizingPanel, IScrollInfo
{
    internal static readonly DependencyProperty ColumnsProperty=DependencyProperty.RegisterAttached(
        "Columns",typeof(int),typeof(GalleryPanel),new FrameworkPropertyMetadata(2,FrameworkPropertyMetadataOptions.Inherits|FrameworkPropertyMetadataOptions.AffectsMeasure));
    internal static readonly DependencyProperty PitchProperty=DependencyProperty.RegisterAttached(
        "Pitch",typeof(double),typeof(GalleryPanel),new FrameworkPropertyMetadata(168d,FrameworkPropertyMetadataOptions.Inherits|FrameworkPropertyMetadataOptions.AffectsMeasure));
    private int Columns=>(int)GetValue(ColumnsProperty);
    private double Pitch=>(double)GetValue(PitchProperty);
    private int firstVisible;
    private int previousColumns;
    private double previousPitch;

    protected override Size MeasureOverride(Size available)
    {
        var owner=ItemsControl.GetItemsOwner(this);
        var count=owner?.Items.Count??0;
        double width=double.IsInfinity(available.Width)?360:available.Width;
        double height=double.IsInfinity(available.Height)?320:available.Height;
        double extent=((count+Columns-1)/Columns)*Pitch;
        if(previousColumns>0&&(previousColumns!=Columns||previousPitch!=Pitch))
        {
            // Reflow around the first visible item, not the old pixel offset.
            int anchor=(int)(VerticalOffset/previousPitch)*previousColumns;
            bool atEnd=VerticalOffset>0&&VerticalOffset+ViewportHeight>=ExtentHeight-1;
            VerticalOffset=Math.Clamp(atEnd?extent-height:anchor/Columns*Pitch,0,Math.Max(0,extent-height));
            ScrollOwner?.InvalidateScrollInfo();
        }
        previousColumns=Columns;previousPitch=Pitch;
        if(width!=ViewportWidth||height!=ViewportHeight||extent!=ExtentHeight)
        {
            ViewportWidth=width;ViewportHeight=height;ExtentHeight=extent;
            VerticalOffset=Math.Clamp(VerticalOffset,0,Math.Max(0,extent-height));
            ScrollOwner?.InvalidateScrollInfo();
        }
        int first=Math.Max(0,(int)(VerticalOffset/Pitch)-1)*Columns;
        int end=Math.Min(count,((int)Math.Ceiling((VerticalOffset+height)/Pitch)+1)*Columns);
        var children=InternalChildren;
        var generator=ItemContainerGenerator;
        for(int i=children.Count-1;i>=0;i--)
        {
            var pos=new GeneratorPosition(i,0);
            int index=generator.IndexFromGeneratorPosition(pos);
            if(index>=first&&index<end)continue;
            if(generator is IRecyclingItemContainerGenerator recycler)recycler.Recycle(pos,1);
            else generator.Remove(pos,1);
            RemoveInternalChildRange(i,1);
        }
        firstVisible=first;
        if(first<end)
        {
            var start=generator.GeneratorPositionFromIndex(first);
            using(generator.StartAt(start,GeneratorDirection.Forward,true))
            {
                for(int index=first;index<end;index++)
                {
                    var child=(UIElement)generator.GenerateNext(out bool add);
                    // Recycled containers can be returned with newlyRealized=false
                    // even after they have been detached from this visual tree.
                    if(add||index-first>=children.Count||children[index-first]!=child)
                    {
                        InsertInternalChild(index-first,child);
                        generator.PrepareItemContainer(child);
                    }
                    child.Measure(new Size(width/Columns,Pitch));
                }
            }
        }
        return new Size(width,height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double cell=final.Width/Columns;
        for(int i=0;i<InternalChildren.Count;i++)
        {
            int index=firstVisible+i;
            InternalChildren[i].Arrange(new Rect(index%Columns*cell,index/Columns*Pitch-VerticalOffset,cell,Pitch));
        }
        return final;
    }

    protected override void OnItemsChanged(object sender,ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender,args);
        if(args.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace or NotifyCollectionChangedAction.Move)
            RemoveInternalChildRange((args.Action==NotifyCollectionChangedAction.Move?args.OldPosition:args.Position).Index,args.ItemUICount);
        InvalidateMeasure();
    }
    protected override void BringIndexIntoView(int index)
    {
        double y=index/Columns*Pitch;
        if(y<VerticalOffset)SetVerticalOffset(y);
        else if(y+Pitch>VerticalOffset+ViewportHeight)SetVerticalOffset(y+Math.Min(Pitch,ViewportHeight)-ViewportHeight);
    }
    public Rect MakeVisible(Visual visual,Rect rectangle)
    {
        if(visual==this||!IsAncestorOf(visual)||rectangle.IsEmpty)return Rect.Empty;
        var rect=visual.TransformToAncestor(this).TransformBounds(rectangle);
        double old=VerticalOffset;
        if(rect.Top<0)SetVerticalOffset(old+rect.Top);
        else if(rect.Bottom>ViewportHeight)SetVerticalOffset(old+Math.Min(rect.Top,rect.Bottom-ViewportHeight));
        rect.Offset(0,old-VerticalOffset);
        return Rect.Intersect(rect,new Rect(0,0,ViewportWidth,ViewportHeight));
    }
    public ScrollViewer? ScrollOwner{get;set;}
    public bool CanHorizontallyScroll{get;set;}
    public bool CanVerticallyScroll{get;set;}
    public double ExtentWidth=>ViewportWidth;
    public double ExtentHeight{get;private set;}
    public double ViewportWidth{get;private set;}
    public double ViewportHeight{get;private set;}
    public double HorizontalOffset=>0;
    public double VerticalOffset{get;private set;}
    public void SetVerticalOffset(double value)
    {
        double target=Math.Clamp(value,0,Math.Max(0,ExtentHeight-ViewportHeight));
        if(VerticalOffset==target||double.IsNaN(target))return;
        VerticalOffset=target;
        InvalidateMeasure();
        ScrollOwner?.InvalidateScrollInfo();
    }
    public void SetHorizontalOffset(double value){}
    public void LineDown()=>SetVerticalOffset(VerticalOffset+32);
    public void LineUp()=>SetVerticalOffset(VerticalOffset-32);
    public void PageDown()=>SetVerticalOffset(VerticalOffset+ViewportHeight);
    public void PageUp()=>SetVerticalOffset(VerticalOffset-ViewportHeight);
    public void MouseWheelDown()=>SetVerticalOffset(VerticalOffset+Math.Min(Pitch,96));
    public void MouseWheelUp()=>SetVerticalOffset(VerticalOffset-Math.Min(Pitch,96));
    public void MouseWheelLeft(){}
    public void MouseWheelRight(){}
    public void LineLeft(){}
    public void LineRight(){}
    public void PageLeft(){}
    public void PageRight(){}
}
