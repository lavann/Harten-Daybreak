using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;

namespace Daybreak;

internal static partial class FileArchive
{
    // TarReader allocates PAX/GNU metadata before returning an entry to
    // the caller. Bound it at the 512-byte framing boundary, including for
    // compressed archives and archives piped from Windows.
    private sealed class TarInput(Stream input, CancellationToken token) : Stream
    {
        private readonly byte[] _record = new byte[512];
        private int _used, _headers;
        private long _remaining, _metadata, _bytes;
        private bool _ended;
        internal long DeclaredSize { get; private set; }

        public override int Read(byte[] bytes, int start, int count) => Read(bytes.AsSpan(start, count));

        public override int Read(Span<byte> bytes)
        {
            token.ThrowIfCancellationRequested();
            int read = input.Read(bytes);
            if ((_bytes += read) > MaxData + 48L * 1024 * 1024) throw Limit();
            var data = bytes[..read];
            while (!data.IsEmpty)
            {
                if (_remaining > 0)
                {
                    int skip = (int)Math.Min(_remaining, data.Length);
                    _remaining -= skip;
                    data = data[skip..];
                    continue;
                }
                int count = Math.Min(data.Length, 512 - _used);
                data[..count].CopyTo(_record.AsSpan(_used));
                data = data[count..];
                _used += count;
                if (_used != 512) continue;
                _used = 0;
                Header(_record);
            }
            return read;
        }

        private static long Number(ReadOnlySpan<byte> field)
        {
            if (field.Length == 12 && BinaryPrimitives.ReadUInt32BigEndian(field) == 0x80000000)
                return BinaryPrimitives.ReadInt64BigEndian(field[4..]);
            long value = 0;
            foreach (byte c in field)
            {
                if (c is 0 or 32) continue;
                if (c is < 48 or > 55) throw new InvalidDataException("Invalid TAR number.");
                value = value * 8 + c - 48;
            }
            return value;
        }

        private void Header(ReadOnlySpan<byte> header)
        {
            if (++_headers > 3 * MaxEntries + 256) throw Limit();
            if (!header.ContainsAnyExcept((byte)0)) { _ended = true; return; }
            int sum = 0;
            for (int i = 0; i < header.Length; i++) sum += i is >= 148 and < 156 ? 32 : header[i];
            if (_ended || Number(header.Slice(148, 8)) != sum) throw new InvalidDataException("Invalid TAR header.");
            long size = Number(header.Slice(124, 12));
            if (size < 0 || size > MaxData) throw Limit();
            if (header[156] is (byte)'x' or (byte)'g' or (byte)'L' or (byte)'K')
            {
                if (size > Chunk || (_metadata += size) > 16 * 1024 * 1024) throw Limit();
            }
            else DeclaredSize = size;
            _remaining = (size + 511) & ~511L;
        }

        internal void Finish()
        {
            // Drain padding and let GZipStream check the trailer before publish.
            Span<byte> pad = stackalloc byte[4096];
            int left = Chunk, read;
            while ((read = Read(pad)) > 0)
                if ((left -= read) < 0 || pad[..read].ContainsAnyExcept((byte)0))
                    throw new InvalidDataException("Unexpected data after the archive.");
            if (!_ended || _used != 0 || _remaining > 0) throw new InvalidDataException("Truncated TAR archive.");
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override void Flush() { }
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
