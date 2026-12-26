using Avalonia;
using Avalonia.Controls;

namespace GeoMarket;

internal sealed class Waterfall : Panel
{
    const double Gap=16;
    internal bool SingleColumn { get; set; }
    double Layout(double width,bool measure)
    {
        var columns=SingleColumn ? 1 : Math.Clamp((int)((width+Gap)/280),1,Math.Clamp(Children.Count,2,4));
        var span=Math.Max(0,(width+Gap)/columns-Gap);
        var heights=new double[columns];
        foreach(var child in Children)
        {
            if(!child.IsVisible) continue;
            var column=Array.IndexOf(heights,heights.Min());
            if(measure) child.Measure(new Size(span,double.PositiveInfinity));
            else child.Arrange(new Rect(column*(span+Gap),heights[column],span,child.DesiredSize.Height));
            heights[column]+=child.DesiredSize.Height+Gap;
        }
        return Math.Max(0,heights.Max()-Gap);
    }
    protected override Size MeasureOverride(Size availableSize)
    {
        var width=double.IsFinite(availableSize.Width)?availableSize.Width:720;
        return new Size(width,Layout(width,true));
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        Layout(finalSize.Width,false);
        return finalSize;
    }
}
