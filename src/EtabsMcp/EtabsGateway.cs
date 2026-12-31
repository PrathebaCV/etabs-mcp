using System.Collections.Concurrent;
using ModelContextProtocol;

namespace EtabsMcp;

/// <summary>
/// Runs every ETABS call, one at a time, on a single STA thread. Each Claude session starts its own server,
/// so a named mutex also keeps separate servers from changing each other's load case selection mid-read.
/// </summary>
public sealed class EtabsGateway : IDisposable
{
    private readonly BlockingCollection<Action> _queue = [];
    private readonly Func<IEtabsSession> _connect;
    private readonly TimeSpan _timeout;

    public EtabsGateway(Func<IEtabsSession> connect, TimeSpan timeout, string lockName = "EtabsMcp")
    {
        _connect = connect;
        _timeout = timeout;
        var thread = new Thread(() =>
        {
            using var otherServers = new Mutex(false, @"Local\" + lockName);
            foreach (var work in _queue.GetConsumingEnumerable())
            {
                try { otherServers.WaitOne(); }
                catch (AbandonedMutexException) { /* Another server was closed mid-call. We now hold the lock. */ }
                try { work(); }
                finally { otherServers.ReleaseMutex(); }
            }
        })
        { IsBackground = true, Name = "ETABS" };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>Attaches to ETABS and runs <paramref name="operation"/>. Failures become readable MCP errors.</summary>
    public async Task<T> RunAsync<T>(Func<IEtabsSession, T> operation, CancellationToken cancellationToken = default)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var abandoned = 0;
        _queue.Add(() =>
        {
            // Skip work whose caller gave up while it was still waiting in the queue.
            if (Volatile.Read(ref abandoned) != 0) return;
            try { done.SetResult(operation(_connect())); }
            catch (Exception e) { done.SetException(e); }
        }, cancellationToken);

        try
        {
            return await done.Task.WaitAsync(_timeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            Volatile.Write(ref abandoned, 1);
            throw new McpException(
                $"ETABS did not answer within {_timeout.TotalSeconds:0} seconds. It may be busy, or have a dialog open. " +
                "Check the ETABS window. For a large results table, ask for fewer load cases.");
        }
        catch (OperationCanceledException)
        {
            Volatile.Write(ref abandoned, 1);
            throw;
        }
        catch (Exception e) when (e is not McpException)
        {
            throw new McpException($"The ETABS call failed: {e.Message}", e);
        }
    }

    public void Dispose() => _queue.CompleteAdding();
}
