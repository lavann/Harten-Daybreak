using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Daybreak;

internal sealed partial class ShellHome
{
    // Independent from the switcher's MRU and Ctrl+number shortcuts. Each
    // secondary bar projects the same order onto its own display's windows.
    private readonly List<string> _dockOrder = new(Keys);
    private readonly Dictionary<StackPanel,TaskbarReorder> _reorders = [];
    private readonly Dictionary<string,string> _livePinSlots = new(StringComparer.Ordinal);
    private string DockSlot(string key) => _livePinSlots.GetValueOrDefault(key,key);
    private static string? DockKey(Button button) => button.Tag as string;

    private void WireStrip(StackPanel strip, ScrollViewer scroll, string? device)
    {
        _windowStrips.Add(strip,device);
        _reorders.Add(strip,new TaskbarReorder(strip,DockKey,
            (source,target,after) => MoveDock(strip,source,target,after),HideHover,scroll));
        scroll.PreviewMouseWheel+=(_,e)=>
        {
            if (scroll.ScrollableWidth<=0) return;
            scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset+(e.Delta>0 ? -WindowButtonWidth : WindowButtonWidth));
            e.Handled=true;
        };
        scroll.ScrollChanged+=(_,e)=>{ if(e.HorizontalChange!=0) HideHover(); };
    }

    private bool MoveDock(StackPanel strip,string source,string target,bool after)
    {
        if (_closing || !IsEnabled || _restoringShellSession || !_reorders.ContainsKey(strip) ||
            (_replacement && !ReplacementActive)) return false;
        bool Current(string key) => strip.Children.OfType<Button>()
            .Any(b => b.IsEnabled && b.IsVisible && DockKey(b)==key);
        if (!Current(source) || !Current(target)) return false;
        var next = TaskbarPins.MoveKey(_dockOrder,DockSlot(source),DockSlot(target),after);
        if (next==null || next.SequenceEqual(_dockOrder)) return false;
        _dockOrder.Clear();
        _dockOrder.AddRange(next);
        SyncDockOrder();
        return true;
    }

    // The primary bar contains every running app. Keep its slots until the
    // corresponding tool or app closes, or until a saved look is restored.
    private void SyncDockOrder()
    {
        if (_closing || !_reorders.ContainsKey(AppDockItems)) return;
        NativeTaskbar.Changed(_taskbar);
        foreach(var pair in _companions.Values)NativeTaskbar.Changed(pair.Bar);
        var available = AppDockItems.Children.OfType<Button>().Where(b=>b.Visibility==Visibility.Visible)
            .Select(b=>DockSlot((string)b.Tag)).ToHashSet(StringComparer.Ordinal);
        _dockOrder.RemoveAll(k=>!available.Contains(k));
        available.ExceptWith(_dockOrder);
        foreach (var button in AppDockItems.Children.OfType<Button>())
        {
            string slot=DockSlot((string)button.Tag);
            if (available.Remove(slot)) _dockOrder.Add(slot);
        }

        // Only built-in pins participate in the optional saved shell look.
        // Moving a running item never implicitly pins it.
        var pinned=_pinned.ToHashSet(StringComparer.Ordinal);
        _pinned.Clear();
        _pinned.AddRange(_dockOrder.Where(pinned.Contains));
        foreach (var strip in _windowStrips.Keys)
        {
            var buttons=strip.Children.OfType<Button>().Where(b=>b.Visibility==Visibility.Visible)
                .ToDictionary(b=>DockSlot((string)b.Tag),StringComparer.Ordinal);
            int index=0;
            foreach (string key in _dockOrder)
            {
                if (!buttons.TryGetValue(key,out var button)) continue;
                if (strip.Children[index]!=button)
                {
                    strip.Children.Remove(button);
                    strip.Children.Insert(index,button);
                }
                button.TabIndex=++index;
            }
        }
    }

    private void AddMoveChoices(Button button, ContextMenu menu)
    {
        MenuItem Move(string caption,int delta)
        {
            var item=new MenuItem { Header=caption, MinHeight=36 };
            menu.Items.Add(item);
            item.Click+=(_,_)=>
            {
                if (button.Parent is StackPanel strip && _reorders.TryGetValue(strip,out var reorder))
                    reorder.Move(button,delta);
            };
            return item;
        }
        var left=Move("Move left",-1);
        var right=Move("Move right",1);
        menu.Opened+=(_,_)=>
        {
            // The supervised trial shares its menu with the Start launcher.
            var order=button.Parent is StackPanel strip && menu.PlacementTarget==button ? _reorders.GetValueOrDefault(strip) : null;
            left.Visibility=right.Visibility=order!=null ? Visibility.Visible : Visibility.Collapsed;
            left.IsEnabled=order?.CanMove(button,-1)==true;
            right.IsEnabled=order?.CanMove(button,1)==true;
        };
    }
}
