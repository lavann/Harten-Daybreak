using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;

namespace Daybreak;

// The embedded library is code from this build. Never consult the current
// directory, PATH or a user-provided DLL name. One verified image per process.
internal sealed unsafe class NativeFileSearch
{
    internal const string Resource = "Daybreak.NativeSearch.dll";
    internal const int RowBytes = 24;
    private static readonly Lazy<NativeFileSearch?> Instance = new(Load);
    internal static NativeFileSearch? Available => Instance.Value;
    internal static bool Required => Environment.GetEnvironmentVariable("DAYBREAK_REQUIRE_NATIVE")=="1";

    [StructLayout(LayoutKind.Sequential)]
    internal struct Row
    {
        internal ulong Letters;
        internal uint Start, Folder;
        internal ushort Directory, Scope;
        internal byte Length, Stem, Words, First;
    }

    private readonly delegate* unmanaged[Cdecl]<Row*,int,byte*,int,int,int> _prepare;
    private readonly delegate* unmanaged[Cdecl]<Row*,int,byte*,int,byte*,int,uint*,int> _match;

    private NativeFileSearch(nint module)
    {
        var abi = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(module,"daybreak_search_abi");
        if (sizeof(Row)!=RowBytes || abi()!=0x00020018) throw new BadImageFormatException();
        _prepare=(delegate* unmanaged[Cdecl]<Row*,int,byte*,int,int,int>)NativeLibrary.GetExport(module,"daybreak_prepare");
        _match=(delegate* unmanaged[Cdecl]<Row*,int,byte*,int,byte*,int,uint*,int>)NativeLibrary.GetExport(module,"daybreak_match");
    }

    internal int Prepare(Span<Row> rows,Span<byte> data,int directories)
    {
        fixed(Row* r=rows)
        fixed(byte* payload=data) return _prepare(r,rows.Length,payload,data.Length,directories);
    }

    internal bool Match(ReadOnlySpan<Row> rows,byte[] data,byte[] request,Span<uint> output)
    {
        if (output.Length<rows.Length) return false;
        fixed(Row* r=rows)
        fixed(byte* payload=data)
        fixed(byte* query=request)
        fixed(uint* scores=output) return _match(r,rows.Length,payload,data.Length,query,request.Length,scores)==0;
    }

    // The .exe stays portable. Extract only the native code to a content-addressed
    // cache, then keep it locked against modification until the loader has mapped it.
    private static NativeFileSearch? Load()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture!=Architecture.X64 ||
            Environment.GetEnvironmentVariable("DAYBREAK_STANDARD_SEARCH")=="1") return null;
        try
        {
            using var bytes=typeof(NativeFileSearch).Assembly.GetManifestResourceStream(Resource);
            if (bytes==null || bytes.Length is <=0 or >16*1024*1024) return null;
            var hash=SHA256.HashData(bytes);
            string temp=Path.GetFullPath(Path.GetTempPath());
            if (!WorkspaceTarget.AvailableFolder(temp)) return null;
            string folder=Path.Combine(temp,"Harten.Daybreak.Native");
            Directory.CreateDirectory(folder);
            if (!WorkspaceTarget.AvailableFolder(folder)) return null;
            string path=Path.Combine(folder,Convert.ToHexString(hash)+".dll");
            if (!File.Exists(path))
            {
                string staged=Path.Combine(folder,Path.GetRandomFileName());
                using (var output=new FileStream(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    bytes.Position=0;
                    bytes.CopyTo(output);
                }
                try { File.Move(staged,path); }
                catch(IOException) when(File.Exists(path)) { File.Delete(staged); }
            }
            if ((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) return null;
            using var held=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if (held.Length!=bytes.Length || !SHA256.HashData(held).AsSpan().SequenceEqual(hash)) return null;
            nint dll=LoadLibraryExW(path,0,0x800); // LOAD_LIBRARY_SEARCH_SYSTEM32 for dependencies
            if (dll==0) return null;
            try { return new NativeFileSearch(dll); }
            catch { NativeLibrary.Free(dll); throw; }
        }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or
            NotSupportedException or ArgumentException or BadImageFormatException or EntryPointNotFoundException or
            DllNotFoundException or CryptographicException) { return null; }
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nint LoadLibraryExW(string file,nint reserved,uint flags);
}
