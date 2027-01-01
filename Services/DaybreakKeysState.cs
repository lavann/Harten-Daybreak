using System;

namespace Daybreak;

internal enum DaybreakKeyAction { Start, Next, Previous, Accept, Cancel, Files, Tasks, Slot1, Slot2, Slot3, Slot4, Slot5, Slot6, Slot7, Slot8, Slot9, Slot10, Arrange, Run }

[Flags]
internal enum ShortcutModifiers { None = 0, Windows = 1, Alt = 2, Control = 4, Shift = 8 }

// State for the shell gestures only. Ordinary keys can cancel a gesture,
// but their values are never retained. All modifiers go through to Windows.
internal sealed class DaybreakKeysState(bool windowsKey, bool altTab, bool files = false, bool tasks = false)
{
    internal const int LeftWin = 0x5b, RightWin = 0x5c, LeftAlt = 0xa4, RightAlt = 0xa5,
        Alt = 0x12, Shift = 0x10, LeftShift = 0xa0, RightShift = 0xa1, Tab = 9, Escape = 0x1b;
    internal readonly record struct Response(DaybreakKeyAction? Action = null, bool Consume = false, bool Mask = false);
    private int _candidate,_numberMask;
    internal const int FileKey = 0x45;
    private bool _masked, _tabHeld, _escHeld, _filesHeld;
    internal bool FilesEnabled => files;
    internal bool TasksEnabled => tasks;
    internal bool EscapeHeld => _escHeld;
    internal bool FilesHeld => _filesHeld;
    internal bool Switching { get; private set; }
    internal bool Pending => _candidate != 0;
    internal bool Tracking => Pending || _numberMask!=0 || Switching || _tabHeld || _escHeld || _filesHeld;

    internal void Reset()
    {
        _numberMask=0;
        _candidate = 0;
        _masked = _tabHeld = _escHeld = _filesHeld = Switching = false;
    }

    internal void CancelSwitch() => Switching = false;
    internal void MaskApplied() => _masked = Pending;

    // Modifiers describe the state before this event. Win+key must work
    // normally even if the user keeps holding Win after releasing that key.
    internal Response Step(int key, bool down, ShortcutModifiers modifiers, bool canSwitch = true, bool canStart = true)
    {
        if (Pending && key != _candidate) _candidate = 0;
        if(windowsKey && key is 0x5A or 0x52)
        {
            int bit=key==0x5A?1024:2048;
            if((_numberMask&bit)!=0)
            {
                if(!down)_numberMask&=~bit;
                return new(Consume:true);
            }
            if(down && canStart && !Switching && modifiers==ShortcutModifiers.Windows)
            {
                _numberMask|=bit;
                return new(key==0x5A?DaybreakKeyAction.Arrange:DaybreakKeyAction.Run,true,true);
            }
        }
        if(windowsKey && key is >=0x30 and <=0x39)
        {
            int bit=1<<(key-0x30);
            if((_numberMask&bit)!=0)
            {
                if(!down)_numberMask&=~bit;
                return new(Consume:true);
            }
            if(down && canStart && !Switching && modifiers==ShortcutModifiers.Windows)
            {
                _numberMask|=bit;
                return new((DaybreakKeyAction)((int)DaybreakKeyAction.Slot1+(key==0x30?9:key-0x31)),true,true);
            }
        }
        if (key == FileKey && _filesHeld)
        {
            _filesHeld = down;
            return new(Consume: true);
        }
        if (files && key == FileKey && down && canStart && !Switching && modifiers == ShortcutModifiers.Windows)
        {
            _filesHeld = true;
            return new(DaybreakKeyAction.Files, Consume: true, Mask: true);
        }
        if (key is LeftWin or RightWin)
        {
            if (!down)
            {
                bool start = _candidate == key && _masked && canStart && (modifiers & ~ShortcutModifiers.Windows) == 0;
                _candidate = 0;
                return start ? new(DaybreakKeyAction.Start) : default;
            }
            if (windowsKey && canStart && modifiers == ShortcutModifiers.None && !Switching)
            {
                _candidate = key;
                _masked = false;
                return new(Mask: true);
            }
        }

        if (!down && key is LeftAlt or RightAlt or Alt)
        {
            if (!Switching) return default;
            Switching = false;
            return new(canSwitch ? DaybreakKeyAction.Accept : DaybreakKeyAction.Cancel);
        }

        // Pair the captured key with its release even after Alt was lifted.
        if (key == Tab && _tabHeld && !down) { _tabHeld = false; return new(Consume: true); }
        if (key == Escape && _escHeld)
        {
            _escHeld = down;
            return new(Consume: true);
        }
        if (!down) return default;
        if (tasks && key == Escape && !Switching && canStart &&
            modifiers == (ShortcutModifiers.Control | ShortcutModifiers.Shift))
        {
            _escHeld = true;
            return new(DaybreakKeyAction.Tasks, Consume: true);
        }

        if (altTab && canSwitch && key == Tab &&
            (modifiers & ~ShortcutModifiers.Shift) == ShortcutModifiers.Alt)
        {
            bool first = !Switching;
            Switching = _tabHeld = true;
            return new((modifiers & ShortcutModifiers.Shift) == 0 ? DaybreakKeyAction.Next : DaybreakKeyAction.Previous,
                Consume: true, Mask: first);
        }
        if (!Switching || key is LeftShift or RightShift or Shift or LeftAlt or RightAlt or Alt) return default;
        Switching = false;
        _escHeld = key == Escape;
        return new(DaybreakKeyAction.Cancel, Consume: _escHeld);
    }
}
