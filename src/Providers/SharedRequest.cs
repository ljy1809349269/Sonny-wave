using System.Threading;

namespace SonnyWave;

// Share only in-flight, immutable, public results. Each observer can leave independently.
// When the last observer leaves, remove the entry before cancelling its transport.
internal sealed class SharedRequest<TKey, TValue> where TKey : notnull
{
    sealed class Work
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly TaskCompletionSource<TValue> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Observers;
    }
    readonly Dictionary<TKey, Work> pending = new();

    internal async Task<TValue> Run(TKey key, Func<CancellationToken, Task<TValue>> fetch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Work work;
        bool start;
        lock (pending)
        {
            start = !pending.TryGetValue(key, out work!);
            if (start) pending.Add(key, work = new Work());
            ++work.Observers;
        }
        if (start) _ = Complete(key, work, fetch);
        try { return await work.Done.Task.WaitAsync(ct).ConfigureAwait(false); }
        finally
        {
            bool cancel = false;
            lock (pending)
            {
                if (--work.Observers == 0 && pending.GetValueOrDefault(key) == work)
                {
                    pending.Remove(key);
                    cancel = true;
                }
            }
            if (cancel)
            {
                try { work.Stop.Cancel(); }
                catch (ObjectDisposedException) { /* Completed between detach and cancellation. */ }
            }
        }
    }

    async Task Complete(TKey key, Work work, Func<CancellationToken, Task<TValue>> fetch)
    {
        try { work.Done.TrySetResult(await fetch(work.Stop.Token).ConfigureAwait(false)); }
        catch (OperationCanceledException) { work.Done.TrySetCanceled(); }
        catch (Exception ex)
        {
            work.Done.TrySetException(ex);
            _ = work.Done.Task.Exception;
        }
        finally
        {
            lock (pending) if (pending.GetValueOrDefault(key) == work) pending.Remove(key);
            work.Stop.Dispose();
        }
    }
}
