namespace FlowForge.Tests.Helpers;

/// <summary>Opens files for a test that counts how often, and how much of them is read. A read past <see cref="FailAfter"/> bytes fails like a broken disk.</summary>
internal sealed class CountedReads
{
    public List<string> Opened { get; } = [];

    public long Bytes { get; private set; }

    public long FailAfter { get; init; } = long.MaxValue;

    public Stream Open(string path)
    {
        Opened.Add(path);
        return new Counted(this, path);
    }

    private sealed class Counted(CountedReads owner, string path) : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0)
    {
        // Reads into a span or without waiting come through here too.
        public override int Read(byte[] buffer, int offset, int count) => Count(base.Read(buffer, offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));

        private int Count(int read)
        {
            owner.Bytes += read;
            return owner.Bytes > owner.FailAfter ? throw new IOException("The disk does not answer.") : read;
        }
    }
}
