using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

namespace Daybreak;

// UI Automation items are created only when an accessibility client asks.
internal sealed class BarPeer(TaskbarSurface surface) : FrameworkElementAutomationPeer(surface)
{
    private readonly ConditionalWeakTable<BarItem,ItemPeer> _peers=new();
    private ItemPeer Peer(BarItem item)=>_peers.GetValue(item,static b=>new ItemPeer(b));
    protected override string GetClassNameCore()=>"DaybreakTaskbar";
    protected override string GetNameCore()=>"Daybreak taskbar";
    protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.ToolBar;
    protected override List<AutomationPeer> GetChildrenCore()=>surface.Ordered.Select(item=>(AutomationPeer)Peer(item)).ToList();
    internal void ReportFocus(BarItem item)
    {
        if(ListenerExists(AutomationEvents.AutomationFocusChanged))Peer(item).RaiseAutomationEvent(AutomationEvents.AutomationFocusChanged);
    }

    private sealed class ItemPeer(BarItem item):AutomationPeer,IInvokeProvider,IScrollItemProvider
    {
        public override object? GetPattern(PatternInterface pattern)=>pattern is PatternInterface.Invoke or PatternInterface.ScrollItem?this:null;
        protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.Button;
        protected override string GetNameCore()=>item.Name;
        protected override string GetHelpTextCore()=>item.Help.Length>0?item.Help:item.ToolTip;
        protected override string GetClassNameCore()=>"DaybreakTask";
        protected override string GetAutomationIdCore()=>item.Tag switch
        {
            "search" when item.Icon!=null=>"StartButton",
            "note"=>"NoteButton","calc"=>"CalcButton","monitor"=>"MonitorButton",
            "files" or "daybreak-files"=>"FilesButton","tray" or "daybreak-tray"=>"TrayButton",
            "notifications" or "notifications-clock"=>"NotificationsButton",
            "home"=>"HomeButton","arrange"=>"ArrangeButton",_=>item.Tag
        };
        protected override string GetAcceleratorKeyCore()=>item.Shortcut;
        protected override string GetAccessKeyCore()=>"";
        protected override string GetItemStatusCore()=>item.Status;
        protected override string GetItemTypeCore()=>"";
        protected override bool IsOffscreenCore()=>!item.IsVisible;
        protected override bool IsEnabledCore()=>item.IsEnabled && item.Parent?.IsEnabled==true;
        protected override bool IsKeyboardFocusableCore()=>IsEnabledCore();
        protected override bool HasKeyboardFocusCore()=>item.Parent is { IsKeyboardFocused:true } s && s.FocusItem==item;
        protected override void SetFocusCore()=>item.Parent?.SelectItem(item);
        protected override bool IsContentElementCore()=>true;
        protected override bool IsControlElementCore()=>true;
        protected override bool IsRequiredForFormCore()=>false;
        protected override bool IsPasswordCore()=>false;
        protected override AutomationOrientation GetOrientationCore()=>AutomationOrientation.None;
        protected override List<AutomationPeer>? GetChildrenCore()=>null;
        protected override AutomationPeer? GetLabeledByCore()=>null;
        protected override Rect GetBoundingRectangleCore()=>item.IsVisible?
            new(item.PointToScreen(default),item.PointToScreen(new Point(item.ActualWidth,item.ActualHeight))):Rect.Empty;
        protected override Point GetClickablePointCore()=>item.IsVisible?
            item.PointToScreen(new Point(item.ActualWidth/2,item.ActualHeight/2)):new Point(double.NaN,double.NaN);
        void IScrollItemProvider.ScrollIntoView()=>item.BringIntoView();
        void IInvokeProvider.Invoke()
        {
            if(!IsEnabledCore())throw new ElementNotEnabledException();
            var owner=item.Parent;
            Dispatcher.InvokeAsync(()=>{
                if(owner!=null && item.Parent==owner && owner.IsVisible && owner.IsEnabled && item.Visible && item.IsEnabled)
                {item.BringIntoView();item.Invoke();}
            });
        }
    }
}
