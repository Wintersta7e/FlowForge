namespace FlowForge.Core.Execution;

/// <summary>Compares two files byte by byte.</summary>
internal static class FileComparison
{
    private const int BlockSize = 81920;

    /// <summary>Opens a file for reading and refuses one that another program is writing, where the system can tell.</summary>
    public static Stream OpenForReading(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, useAsync: true);

    /// <summary>True when both files hold the same bytes. Stops at the first block that differs.</summary>
    public static async Task<bool> HaveSameBytesAsync(string path, string other, Func<string, Stream> open, CancellationToken ct)
    {
        Stream first = open(path);
        await using (first.ConfigureAwait(false))
        {
            Stream second = open(other);
            await using (second.ConfigureAwait(false))
            {
                byte[] firstBlock = new byte[BlockSize];
                byte[] secondBlock = new byte[BlockSize];
                while (true)
                {
                    int firstRead = await first.ReadAtLeastAsync(firstBlock, BlockSize, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                    int secondRead = await second.ReadAtLeastAsync(secondBlock, BlockSize, throwOnEndOfStream: false, ct).ConfigureAwait(false);

                    // Checked before anything is concluded: a run cancelled during the last read has no answer.
                    ct.ThrowIfCancellationRequested();
                    if (!firstBlock.AsSpan(0, firstRead).SequenceEqual(secondBlock.AsSpan(0, secondRead)))
                    {
                        return false;
                    }

                    if (firstRead < BlockSize)
                    {
                        return true;
                    }
                }
            }
        }
    }
}
