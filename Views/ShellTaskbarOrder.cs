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
    private readonly Dictionary<string,string> _livePinSlots = new(StringComparer.Ordinal);
    private string DockSlot(string key) => _livePinSlots.GetValueOrDefault(key,key);
    private void WireStrip(TaskbarSurface strip,string? device)
    {
        _windowStrips.Add(strip,device);
        strip.MoveItem=(source,target,after)=>MoveDock(strip,source,target,after);
        strip.HidePreviews=HideHover;
    }
    private bool MoveDock(TaskbarSurface strip,string source,string target,bool after)
    {
        if (_closing || !IsEnabled || _restoringShellSession || !_windowStrips.ContainsKey(strip) ||
            (_replacement && !ReplacementActive)) return false;
        bool Current(string key) => strip.Apps
            .Any(b => b.IsEnabled && b.Visible && b.Tag==key);
        if (!Current(source) || !Current(target)) return false;
        var next = TaskbarPins.MoveKey(_dockOrder,DockSlot(source),DockSlot(target),after);
        if (next==null || next.SequenceEqual(_dockOrder)) return false;
        _dockOrder.Clear();
        _dockOrder.AddRange(next);
        SyncDockOrder();
        return true;
    }

    private void SyncDockOrder()
    {
        if(_closing || !_windowStrips.ContainsKey(DockFrame))return;
        var available=DockFrame.Apps.Where(b=>b.Visible).Select(b=>DockSlot(b.Tag)).ToHashSet(StringComparer.Ordinal);
        _dockOrder.RemoveAll(k=>!available.Contains(k));
        available.ExceptWith(_dockOrder);
        foreach(var b in DockFrame.Apps)
        {
            var key=DockSlot(b.Tag);
            if(available.Remove(key))_dockOrder.Add(key);
        }
        var pinned=_pinned.ToHashSet(StringComparer.Ordinal);
        _pinned.Clear();
        _pinned.AddRange(_dockOrder.Where(pinned.Contains));
        foreach(var strip in _windowStrips.Keys)
        {
            var buttons=strip.Apps.Where(b=>b.Visible).ToDictionary(b=>DockSlot(b.Tag),StringComparer.Ordinal);
            int index=0;
            foreach(var key in _dockOrder)if(buttons.TryGetValue(key,out var button))strip.Place(button,index++);
            strip.Sync();
        }
    }

    private void AddMoveChoices(BarItem button, ContextMenu menu)
    {
        MenuItem Move(string caption,int delta)
        {
            var item=new MenuItem { Header=caption, MinHeight=36 };
            menu.Items.Add(item);
            item.Click+=(_,_)=>
            {
                button.Parent?.Move(button,delta);
            };
            return item;
        }
        var left=Move("Move left",-1);
        var right=Move("Move right",1);
        menu.Opened+=(_,_)=>
        {
            // The supervised trial shares its menu with the Start launcher.
            var order=menu.PlacementTarget==button.Parent?button.Parent:null;
            left.Visibility=right.Visibility=order!=null ? Visibility.Visible : Visibility.Collapsed;
            left.IsEnabled=order?.CanMove(button,-1)==true;
            right.IsEnabled=order?.CanMove(button,1)==true;
        };
    }
}
