using System;
using System.Linq;
using System.Windows;
using System.Threading.Tasks;
using System.Windows.Automation.Peers;

namespace Daybreak;

internal sealed partial class StartSurface
{
    internal void Press(string key)
    {
        var index=Enumerable.Range(0,Items.Count).First(i=>Items[i].Key==key);
        Select(new(index));
        Reveal();
        if(!IsEnabled || !IsVisible || !Items[index].Enabled || !Reachable(Current))
            throw new InvalidOperationException("Start command unavailable: "+key);
        Invoke(Current);
    }
    private bool Reachable(StartHit hit)
    {
        var r=Rect.Intersect(Bounds(hit),new Rect(RenderSize));
        return !r.IsEmpty && Hit(new Point(r.X+r.Width/2,r.Y+r.Height/2))==hit;
    }
    internal void Exercise()
    {
        if(!IsVisible || Items.Count<1 || (!SystemParameters.HighContrast && !Native))
            throw new InvalidOperationException("Start presentation unavailable: "+Name);
        var peer=UIElementAutomationPeer.CreatePeerForElement(this);
        if(peer?.GetChildren()?.FirstOrDefault() is not {} first)
            throw new InvalidOperationException(Name+" has no automation children.");
        if(first.GetName().Length==0 || first.GetName()!=Items[0].Name)
            throw new InvalidOperationException(Name+" has a stale automation result.");
        if(first.GetPattern(PatternInterface.Invoke)==null)
            throw new InvalidOperationException(Name+" has no invoke pattern.");
        if(first.GetBoundingRectangle().IsEmpty)
            throw new InvalidOperationException($"{Name} first item is offscreen at {_offset} in {RenderSize}.");
        if(!Tabs)
        {
            int previous=SelectedIndex;
            foreach(int i in new[]{Items.Count-1,0})
            {
                SelectedIndex=i;
                Reveal();
                if(!Parts(i).All(Reachable))throw new InvalidOperationException("Start hit test failed.");
            }
            SelectedIndex=previous;
            Reveal();
        }
    }
}

internal partial class Launcher
{
    // Reparent just the menu into the test host. Loaded would read the
    // operator's profile and installed apps, which this fixture must not do.
    internal FrameworkElement SampleStart()
    {
        _apps=Enumerable.Range(1,180).Select(i=>new InstalledApp("sample:"+i,$"Example {i:000}","Sample","\uECAA")).ToArray();
        Choose("Apps");
        if(Results.Items.Count<20)throw new InvalidOperationException("No sample results.");
        var body=(FrameworkElement)Content;
        Content=null;
        return body;
    }

    internal async Task ExerciseStartAsync()
    {
        Results.Exercise();
        Scopes.Exercise();
        Scopes.Press("Tools");
        if(_scope!="Tools" || Results.Items.Count==0 || Results.Items.Any(t=>t is not Row {Entry.Kind:"Tools"}))
            throw new InvalidOperationException("Start category filtering failed.");
        Results.Exercise();
        Scopes.Press("Apps");
        Query.Text="Example 101";
        if(Results.SelectedItem?.Title!="Example 101")throw new InvalidOperationException("Start application filter failed.");
        Query.Clear();
        var first=Results.SelectedItem;
        var invoked=false;
        Results.Action=(item,part)=>invoked=ReferenceEquals(first,item) && part==StartPart.Pin;
        Results.Invoke(new(0,StartPart.Pin));
        if(!invoked)throw new InvalidOperationException("Pin did not target the first row.");
        if(Results.Child is StartDisplay child)
        {
            Results.Fallback(child);
            await Task.Delay(60);
            if(Results.Native || Results.Child!=null || !Results.IsVisible)throw new InvalidOperationException("Start fallback failed.");
            Results.Visibility=Visibility.Collapsed;
            Results.Visibility=Visibility.Visible;
            await Task.Delay(160);
            Results.Exercise();
        }
    }
}
