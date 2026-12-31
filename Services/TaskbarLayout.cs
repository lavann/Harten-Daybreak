using System;

namespace Daybreak;

// The same whole-slot geometry is used by painting, pointer input, keyboard
// scrolling and automation. Widths are logical pixels after density scaling.
internal readonly record struct TaskbarLayout(int Count,int First,int Visible,bool Arrows,double Left,double Slot)
{
    internal static TaskbarLayout Fit(int count,double left,double width,double slot,int offset)
    {
        int capacity=(int)Math.Max(0,Math.Floor(width/slot));
        bool arrows=capacity>=3 && count>capacity;
        int visible=Math.Min(count,arrows?capacity-2:capacity);
        return new(count,Math.Clamp(offset,0,count-visible),visible,arrows,left+(arrows?slot:0),slot);
    }
    internal int Reveal(int index)=>index<First?index:index>=First+Visible?index-Visible+1:First;
    internal int Hit(double x)
    {
        int i=(int)Math.Floor((x-Left)/Slot);
        return i>=0 && i<Visible?First+i:-1;
    }
}
