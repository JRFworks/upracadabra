namespace Upracadabra.Core.Presentation;
public sealed class DetailsSizingPolicy
{
    public double AddedHeight{get;private set;}
    public bool Expanded{get;private set;}
    private double pendingRemoval;
    public double Expand(double current,double minimum,double workArea,double requested,bool maximized)
    {
        if(Expanded)return current;Expanded=true;pendingRemoval=0;
        var target=maximized?current:Math.Clamp(current+Math.Max(0,requested),minimum,Math.Max(minimum,workArea));
        AddedHeight=Math.Max(0,target-current);return target;
    }
    public double Collapse(double current,double minimum,double workArea,bool maximized)
    {
        if(!Expanded)return current;Expanded=false;
        if(maximized){pendingRemoval=AddedHeight;AddedHeight=0;return current;}
        var target=Math.Clamp(current-AddedHeight,minimum,Math.Max(minimum,workArea));AddedHeight=0;pendingRemoval=0;return target;
    }
    public double Restore(double current,double minimum,double workArea)
    {
        var target=Math.Clamp(current-pendingRemoval,minimum,Math.Max(minimum,workArea));pendingRemoval=0;return target;
    }
}
