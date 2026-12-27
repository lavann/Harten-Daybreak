using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.ComponentModel;

// Only the verified Explorer instance in the disposable Windows 11 guest.
public static class GuestExplorer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct UniqueProcess {
        public uint Id;
        public System.Runtime.InteropServices.ComTypes.FILETIME Start;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct ProcessInfo {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string Service;
        public int Type;
        public uint Status,Session;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }
    [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)] static extern int RmStartSession(out uint session,uint flags,StringBuilder key);
    [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)] static extern int RmRegisterResources(uint session,uint fileCount,IntPtr files,uint count,UniqueProcess[] processes,uint services,IntPtr names);
    [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint session,out uint needed,ref uint count,[In,Out] ProcessInfo[] info,out uint reboot);
    [DllImport("rstrtmgr.dll")] static extern int RmShutdown(uint session,uint flags,IntPtr callback);
    [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);
    static void Ensure(int result) { if(result!=0)throw new Win32Exception(result); }
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string name,string title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle,out int pid);
    public static int Owner() {
        int pid;
        return GetWindowThreadProcessId(GetShellWindow(),out pid)==0?0:pid;
    }
    public static bool Tray() {
        int pid;
        return GetWindowThreadProcessId(FindWindow("Shell_TrayWnd",null),out pid)!=0 && pid==Owner();
    }
    public static void Exit(Process app,string exe) {
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            app.SessionId!=Process.GetCurrentProcess().SessionId || Owner()!=app.Id ||
            !string.Equals(app.MainModule.FileName,exe,StringComparison.OrdinalIgnoreCase) || app.ProcessName!="explorer")
            throw new InvalidOperationException("Unexpected shell");
        long start=app.StartTime.ToFileTime();
        var target = new UniqueProcess { Id=(uint)app.Id, Start = new System.Runtime.InteropServices.ComTypes.FILETIME {dwHighDateTime=(int)(start>>32),dwLowDateTime=unchecked((int)start)} };
        uint session;
        Ensure(RmStartSession(out session,0,new StringBuilder(33)));
        try {
            Ensure(RmRegisterResources(session,0,IntPtr.Zero,1,new[]{target},0,IntPtr.Zero));
            uint needed,reboot,count=1;
            var data = new ProcessInfo[1];
            Ensure(RmGetList(session,out needed,ref count,data,out reboot));
            if(reboot!=0 || count!=1 || data[0].Process.Id!=target.Id ||
               data[0].Process.Start.dwHighDateTime!=target.Start.dwHighDateTime ||
               data[0].Process.Start.dwLowDateTime!=target.Start.dwLowDateTime ||
               data[0].Session!=app.SessionId || data[0].Type!=4)
                throw new InvalidOperationException("Unexpected application scope");
            Ensure(RmShutdown(session,0,IntPtr.Zero));
        } finally { RmEndSession(session); }
    }
}
