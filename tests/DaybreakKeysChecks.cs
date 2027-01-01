using System;
using static Daybreak.DaybreakKeysState;
using static Daybreak.ShortcutModifiers;

namespace Daybreak;

internal static class DaybreakKeysChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        const ShortcutModifiers alt = ShortcutModifiers.Alt;
        const ShortcutModifiers shift = ShortcutModifiers.Shift;
        var state = new DaybreakKeysState(true, true);
        for(int digit=0;digit<10;digit++)
        {
            int code=0x30+digit;
            var slots=new DaybreakKeysState(true,false);
            expect(slots.Step(code,true,None)==default && slots.Step(code,true,Windows|shift)==default,"ordinary and modified digits pass through");
            slots.Step(LeftWin,true,None);
            var action=slots.Step(code,true,Windows);
            expect(action.Consume && (int)action.Action! ==(int)DaybreakKeyAction.Slot1+(digit==0?9:digit-1) &&
                slots.Step(code,true,Windows).Action==null && slots.Step(code,false,Windows).Consume &&
                slots.Step(LeftWin,false,Windows).Action==null && !slots.Tracking,"Win+number runs once without Start");
        }
        var hotkeys=new DaybreakKeysState(true,false);
        expect(hotkeys.Step(0x5a,true,Windows).Action==DaybreakKeyAction.Arrange && hotkeys.Step(0x5a,false,None).Consume,"Windows Z arrangement");
        expect(hotkeys.Step(0x52,true,Windows).Action==DaybreakKeyAction.Run && hotkeys.Step(0x52,false,None).Consume &&
            hotkeys.Step(0x52,true,Control)==default,"Windows R only");
        var tasks = new DaybreakKeysState(false, false, tasks: true);
        const ShortcutModifiers chord = Control | shift;
        expect(state.Step(Escape, true, chord) == default && tasks.Step(Escape, true, chord, canStart:false) == default,
            "Ctrl+Shift+Esc is native by default and when Daybreak is busy");
        foreach (var other in new[] { None, Control, shift, chord | alt, chord | Windows })
            expect(tasks.Step(Escape,true,other) == default,"other Escape combinations remain native");
        expect(tasks.Step(Escape,true,chord) is { Action: DaybreakKeyAction.Tasks, Consume: true, Mask: false } &&
            tasks.Step(Escape,true,chord) is { Action:null, Consume:true } &&
            tasks.Step(Escape,false,None).Consume && !tasks.Tracking, "one Task Manager per supported chord");
        foreach (bool startAlso in new[] { true, false })
        {
            var files = new DaybreakKeysState(startAlso, false, files: true);
            files.Step(LeftWin, true, None);
            files.MaskApplied();
            expect(files.Step(FileKey, true, Windows) is { Consume: true, Action: DaybreakKeyAction.Files } &&
                files.Step(FileKey, true, Windows) is { Consume: true, Action: null } &&
                files.Step(LeftWin, false, Windows) == default && files.Step(FileKey, false, None).Consume &&
                !files.Tracking, "Win+E opens Files once without also opening Start");
            foreach (var other in new[] { None, Windows | Control, Windows | alt, Windows | shift })
                expect(files.Step(FileKey, true, other) == default, "unrelated E key combinations pass through");
            expect(files.Step(FileKey, true, Windows, canStart: false) == default,
                "busy desktop retains the system Win+E action");
        }
        foreach (int key in new[] { LeftWin, RightWin })
        {
            expect(state.Step(key, true, None) is { Mask: true, Consume: false, Action: null },
                "allow native Win down while asking to suppress the stock menu");
            state.MaskApplied();
            expect(state.Step(key, true, Windows) == default &&
                state.Step(key, false, Windows) is { Action: DaybreakKeyAction.Start, Consume: false } &&
                state.Step(key, false, None) == default, "one Start action per Win tap, including autorepeat");
            state.Step(key, true, None);
            expect(state.Step(key, false, Windows) == default, "unavailable mask leaves the Win tap native");
            expect(state.Step(key, true, None, canStart: false) == default &&
                state.Step(key, false, Windows) == default, "a modal dialog leaves Win with Windows");
            state.Step(key, true, None);
            state.MaskApplied();
            expect(state.Step(key, false, Windows, canStart: false) == default,
                "do not open Start after losing UI availability");
            foreach (int next in new[] { 0x45, 0x49, 0x44, 0x4c, 0x53, Tab, LeftShift, RightShift, LeftAlt })
            {
                state.Step(key, true, None);
                state.MaskApplied();
                expect(state.Step(next, true, Windows) == default && state.Step(next, false, Windows) == default &&
                    state.Step(key, true, Windows) == default && state.Step(key, false, Windows) == default,
                    "Win chord stays native even if Win repeats after the other key was released");
            }
            expect(state.Step(key, true, Control) == default && state.Step(key, false, Windows) == default,
                "a held modifier disqualifies a Win tap");
        }
        state.Step(LeftWin, true, None);
        state.MaskApplied();
        expect(state.Step(RightWin, true, Windows) == default && state.Step(LeftWin, false, Windows) == default &&
            state.Step(RightWin, false, Windows) == default, "pressing both Win keys is not a tap");
        foreach (var held in new[] { None, shift, Control, alt | Control, alt | Windows, alt | Control | shift })
            expect(state.Step(Tab, true, held) == default && state.Step(Tab, false, held) == default,
                "plain Tab, Shift+Tab, Ctrl+Tab, AltGr and Windows shortcuts remain native");
        expect(state.Step(Tab, true, alt, false) == default && !state.Switching, "no window candidates or a modal dialog");
        expect(state.Step(Tab, true, alt) is { Consume: true, Mask: true, Action: DaybreakKeyAction.Next } &&
            state.Step(Tab, false, alt).Consume && state.Switching, "hold Alt to cycle the switcher");
        expect(state.Step(LeftShift, true, alt) == default &&
            state.Step(Tab, true, alt | shift) is { Consume: true, Mask: false, Action: DaybreakKeyAction.Previous } &&
            state.Step(Tab, true, alt | shift).Action == DaybreakKeyAction.Previous, "reverse and repeated Tab");
        expect(state.Step(LeftAlt, false, alt | shift) is { Action: DaybreakKeyAction.Accept, Consume: false } &&
            state.Step(Tab, false, shift).Consume && !state.Tracking, "release Alt first without a stray Tab key-up");
        expect(state.Step(Tab, true, alt | shift).Action == DaybreakKeyAction.Previous &&
            state.Step(Tab, false, alt).Consume &&
            state.Step(Escape, true, alt) is { Consume: true, Action: DaybreakKeyAction.Cancel } &&
            state.Step(Escape, true, alt) is { Consume: true, Action: null } &&
            state.Step(Escape, false, alt).Consume && state.Step(RightAlt, false, alt) == default,
            "Escape cancels exactly once, preserving Alt release");
        state.Step(Tab, true, alt);
        state.CancelSwitch();
        expect(state.Step(Tab, false, alt).Consume && state.Step(LeftAlt, false, alt) == default,
            "overlay dismissal cannot trigger a second selection");
        state.Step(Tab, true, alt);
        expect(state.Step(0x7a, true, alt | shift | Control) is { Action: DaybreakKeyAction.Cancel, Consume: false },
            "emergency restore always passes through");
        state.Reset();
        expect(state.Step(LeftAlt, false, alt) == default && !state.Tracking, "loss of availability clears pending input");
        expect(new DaybreakKeysState(true, false).Step(Tab, true, alt) == default &&
            new DaybreakKeysState(false, true).Step(LeftWin, true, None) == default,
            "Start and switching are independently optional");
        expect(DaybreakKeys.Start(false, false, () => true, _ => { }) == null,
            "disabled shortcuts never install an input handler");
    }
}
