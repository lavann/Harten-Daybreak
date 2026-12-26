using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Daybreak;

internal static partial class FileArchive
{
    // Command Centre only. Windows bsdtar can read several formats which
    // .NET cannot. Convert into a pipe, never let the helper extract to disk.
    // The normal TAR path above validates names, types, quotas and the mark.
    private static void ConvertToTar(FileItem item, FileStream source, Action<Stream> consume, CancellationToken token)
    {
        Span<byte> signature = stackalloc byte[8];
        source.ReadExactly(signature);
        bool seven = signature[..6].SequenceEqual(new byte[] { 0x37, 0x7a, 0xbc, 0xaf, 0x27, 0x1c });
        bool rar = signature[..7].SequenceEqual("Rar!\u001a\u0007\0"u8) ||
            signature.SequenceEqual("Rar!\u001a\u0007\u0001\0"u8);
        if (item.Name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ? !seven : !rar)
            throw new InvalidDataException("The archive header and file type don’t match.");

        string program = Path.Combine(Environment.SystemDirectory, "tar.exe");
        if (!File.Exists(program) || File.GetAttributes(program).HasFlag(FileAttributes.ReparsePoint))
            throw new NotSupportedException("This Windows installation has no supported archive helper.");
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList = { "-c", "-P", "--format=pax", "--no-acls", "--no-xattrs", "-f", "-", "@" + item.Path }
        };
        start.Environment.Clear();
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        start.Environment["SystemRoot"] = windows;
        start.Environment["windir"] = windows;
        start.Environment["PATH"] = Environment.SystemDirectory;
        token.ThrowIfCancellationRequested();
        using var child = Process.Start(start) ?? throw new IOException("Couldn’t start Windows archive support.");
        void Stop()
        {
            try { if (!child.HasExited) child.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        using var registration = timeout.Token.Register(Stop);
        try
        {
            child.StandardInput.Close();
            _ = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            consume(child.StandardOutput.BaseStream);
            token.ThrowIfCancellationRequested();
            if (!child.WaitForExit(5000) || child.ExitCode != 0 || timeout.IsCancellationRequested)
                throw new InvalidDataException("Windows couldn’t read this archive. Check its format, encryption or integrity.");
        }
        finally { Stop(); }
    }
}
