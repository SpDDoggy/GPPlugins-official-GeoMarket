using Avalonia;
using Avalonia.Controls;

namespace GeoMarket;

internal sealed class Waterfall : Panel
{
    const double Gap=16;
    double Layout(double width,bool measure)
    {
        var columns=Math.Clamp((int)((width+Gap)/300),1,4);
        // Keep the two default columns when the dialog is resized to its minimum.
        if(width>=540 && columns<2) columns=2;
        columns=Math.Min(columns,Math.Max(2,Children.Count));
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
