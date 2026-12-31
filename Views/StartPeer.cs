using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

namespace Daybreak;

internal sealed class StartPeer(StartSurface view):FrameworkElementAutomationPeer(view)
{
    private IReadOnlyList<StartRow>? _rows;
    private readonly Dictionary<StartHit,Item> _items=[];
    protected override string GetClassNameCore()=>"DaybreakStart";
    protected override AutomationControlType GetAutomationControlTypeCore()=>view.Tabs?AutomationControlType.ToolBar:AutomationControlType.List;
    private Item For(StartHit hit)
    {
        if(!ReferenceEquals(_rows,view.Items)){_rows=view.Items;_items.Clear();}
        if(!_items.TryGetValue(hit,out var item))_items[hit]=item=new(view,hit,view.Items[hit.Index]);
        return item;
    }
    protected override List<AutomationPeer> GetChildrenCore()=>
        Enumerable.Range(0,view.Items.Count).SelectMany(view.Parts).Select(hit=>(AutomationPeer)For(hit)).ToList();
    internal void ReportFocus(StartHit hit)
    {
        if(ListenerExists(AutomationEvents.AutomationFocusChanged))For(hit).RaiseAutomationEvent(AutomationEvents.AutomationFocusChanged);
    }

    private sealed class Item(StartSurface owner,StartHit hit,StartRow row):AutomationPeer,IInvokeProvider,IScrollItemProvider
    {
        private bool Current=>hit.Index<owner.Items.Count && ReferenceEquals(row,owner.Items[hit.Index]);
        private Rect Visible
        {
            get
            {
                if(!Current || !owner.IsVisible || PresentationSource.FromVisual(owner)==null)return Rect.Empty;
                return Rect.Intersect(owner.Bounds(hit),new Rect(owner.RenderSize));
            }
        }
        public override object? GetPattern(PatternInterface pattern)=>pattern is PatternInterface.Invoke or PatternInterface.ScrollItem?this:null;
        protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.Button;
        protected override string GetNameCore()=>Current?owner.Label(hit):"";
        protected override string GetHelpTextCore()=>row.Hint;
        protected override string GetClassNameCore()=>"DaybreakStartItem";
        protected override string GetAutomationIdCore()=>owner.Tiles && row.Key.Length>0?
            "Start"+char.ToUpperInvariant(row.Key[0])+row.Key[1..]:$"Start{owner.Name}{hit.Index}{hit.Part}";
        protected override string GetAcceleratorKeyCore()=>row.Shortcut;
        protected override string GetAccessKeyCore()=>"";
        protected override string GetItemStatusCore()=>owner.SelectedIndex==hit.Index?"Selected":row.Status;
        protected override string GetItemTypeCore()=>"";
        protected override bool IsOffscreenCore()=>Visible.IsEmpty;
        protected override bool IsEnabledCore()=>Current && owner.IsEnabled && row.Enabled;
        protected override bool IsKeyboardFocusableCore()=>IsEnabledCore();
        protected override bool HasKeyboardFocusCore()=>Current && owner.IsKeyboardFocused && hit==owner.Current;
        protected override void SetFocusCore(){if(IsEnabledCore())owner.FocusRow(hit);}
        protected override bool IsContentElementCore()=>true;
        protected override bool IsControlElementCore()=>true;
        protected override bool IsRequiredForFormCore()=>false;
        protected override bool IsPasswordCore()=>false;
        protected override AutomationOrientation GetOrientationCore()=>AutomationOrientation.None;
        protected override List<AutomationPeer>? GetChildrenCore()=>null;
        protected override AutomationPeer? GetLabeledByCore()=>null;
        protected override Rect GetBoundingRectangleCore()=>Visible is {IsEmpty:false} r?
            new(owner.PointToScreen(r.TopLeft),owner.PointToScreen(r.BottomRight)):Rect.Empty;
        protected override Point GetClickablePointCore()=>Visible is {IsEmpty:false} r?
            owner.PointToScreen(new Point(r.X+r.Width/2,r.Y+r.Height/2)):new(double.NaN,double.NaN);
        void IScrollItemProvider.ScrollIntoView(){if(Current){owner.Select(hit);owner.Reveal();}}
        void IInvokeProvider.Invoke()
        {
            if(!IsEnabledCore())throw new ElementNotEnabledException();
            Dispatcher.InvokeAsync(()=>{if(IsEnabledCore() && owner.IsVisible){owner.Select(hit);owner.Reveal();owner.Invoke(hit);}});
        }
    }
}
