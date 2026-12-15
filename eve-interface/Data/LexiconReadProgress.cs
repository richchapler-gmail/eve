using System;
using System.IO;

namespace maas.Data;

// A lexicon file read through to its converter, saying how far it has got every 256 MB, so a long conversion reads as moving in Logs.
public sealed class LexiconReadProgress : Stream
{
    private const long ReportEvery = 256L << 20;

    private readonly Stream _inner;
    private readonly string _name;
    private readonly Action<string> _report;
    private long _read;
    private long _nextReport = ReportEvery;

    public LexiconReadProgress(Stream inner, string name, Action<string> report)
    {
        _inner = inner;
        _name = name;
        _report = report;
    }

    public static string Line(string name, long read, long? length)
        => length is > 0 ? $"Converting {name}: {read >> 20:N0} of {length.Value >> 20:N0} MB" : $"Converting {name}: {read >> 20:N0} MB";

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = _inner.Read(buffer, offset, count);
        _read += read;
        if (_read >= _nextReport)
        {
            _nextReport += ReportEvery;
            _report(Line(_name, _read, _inner.CanSeek ? _inner.Length : null));
        }
        return read;
    }

    public override bool CanRead => true;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _inner.Dispose();
        base.Dispose(disposing);
    }
}
