using System.Threading.Channels;

namespace FurpaMerkezApi.WebApi.Logging;

internal sealed class BufferedLogWriter : IDisposable
{
    private const int BatchSize = 100;
    private const long MaxCharacters = 8 * 1024 * 1024;
    private readonly Channel<FileEntry> queue = Channel.CreateBounded<FileEntry>(
        new BoundedChannelOptions(4096) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly Task consumer;
    private long characters;
    private int pending;

    internal BufferedLogWriter(LogFileWriter writer)
    {
        // İlk istek ve kullanıcı bağlamını uygulamanın ömrü boyunca tutma.
        if (ExecutionContext.IsFlowSuppressed())
        {
            consumer = Task.Run(() => ConsumeAsync(writer));
        }
        else
        {
            using var suppressed = ExecutionContext.SuppressFlow();
            consumer = Task.Run(() => ConsumeAsync(writer));
        }
    }

    internal void Enqueue(FileEntry entry)
    {
        Interlocked.Increment(ref pending);
        if (Interlocked.Add(ref characters, entry.Text.Length) <= MaxCharacters &&
            queue.Writer.TryWrite(entry)) return;
        Interlocked.Add(ref characters, -entry.Text.Length);
        Interlocked.Decrement(ref pending);
        FileLogDiagnostics.Failed(1);
    }

    private async Task ConsumeAsync(LogFileWriter writer)
    {
        var reader = queue.Reader;
        var batch = new List<FileEntry>(BatchSize);
        while (await reader.WaitToReadAsync())
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try
            {
                do
                {
                    while (batch.Count < BatchSize && reader.TryRead(out var entry))
                        batch.Add(entry);
                }
                while (batch.Count < BatchSize && await reader.WaitToReadAsync(timeout.Token));
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }

            writer.Write(batch);
            foreach (var item in batch)
                Interlocked.Add(ref characters, -item.Text.Length);
            Interlocked.Add(ref pending, -batch.Count);
            batch.Clear();
        }
    }

    public void Dispose()
    {
        queue.Writer.TryComplete();
        if (!consumer.Wait(TimeSpan.FromSeconds(5)))
            FileLogDiagnostics.Failed(Volatile.Read(ref pending), new TimeoutException());
    }
}
