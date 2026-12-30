using System;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Daybreak;

// A running app may have several representations on different monitors.
// Build the menu only on first use. Keep the original controller and target.
internal static class TaskbarMenus
{
    private static readonly ConditionalWeakTable<Button,Action> Factories=new();
    internal static void Defer(Button target,Action build)
    {
        Factories.Add(target,build);
        target.PreviewMouseRightButtonDown+=PrepareMouse;
        target.PreviewKeyDown+=PrepareKey;
        target.ContextMenuOpening+=Open;
    }

    internal static ContextMenu? Prepare(Button target)
    {
        if(Factories.TryGetValue(target,out var create))
        {
            Factories.Remove(target);
            target.PreviewMouseRightButtonDown-=PrepareMouse;
            target.PreviewKeyDown-=PrepareKey;
            target.ContextMenuOpening-=Open;
            create();
        }
        return target.ContextMenu;
    }
    private static void PrepareMouse(object sender,MouseButtonEventArgs e)=>Prepare((Button)sender);
    private static void PrepareKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Apps || (e.Key==Key.F10 && Keyboard.Modifiers==ModifierKeys.Shift))
            Prepare((Button)sender);
    }
    private static void Open(object sender,ContextMenuEventArgs e)
    {
        if(sender is not Button { IsEnabled:true, IsVisible:true } button || Prepare(button) is not {} menu)return;
        // Touch or automation can open without a preceding mouse/key event.
        e.Handled=true;
        menu.PlacementTarget=button;
        menu.Placement=e.CursorLeft<0?PlacementMode.Bottom:PlacementMode.MousePoint;
        menu.IsOpen=true;
    }
}
