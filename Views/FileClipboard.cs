using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace Daybreak;

internal static class FileClipboard
{
    private const string DropEffect="Preferred DropEffect";
    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] internal static extern bool IsClipboardFormatAvailable(uint id);
    [DllImport("user32.dll")] internal static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] internal static extern bool CloseClipboard();
    [DllImport("user32.dll")] internal static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] internal static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] internal static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] internal static extern nuint GlobalSize(nint memory);
    internal static bool RequestedMove()
    {
        uint format=RegisterClipboardFormat(DropEffect);
        if(format==0 || !OpenClipboard(0))return false;
        try
        {
            var handle=GetClipboardData(format);
            if(handle==0 || GlobalSize(handle)<4)return false;
            var p=GlobalLock(handle);
            if(p==0)return false;
            try{return Marshal.ReadInt32(p)==2;}finally{GlobalUnlock(handle);}
        }
        finally{CloseClipboard();}
    }

    internal static string[] Paths()=>Clipboard.GetFileDropList().Cast<string>().ToArray();
    internal static void Publish(string[] paths,bool move)
    {
        var data=new DataObject();
        var files=new StringCollection();
        files.AddRange(paths);
        data.SetFileDropList(files);
        data.SetData(DropEffect,new MemoryStream(BitConverter.GetBytes(move?2:1)),false);
        Clipboard.SetDataObject(data,true);
    }
}
