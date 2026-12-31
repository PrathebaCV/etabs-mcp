using System.Collections.Concurrent;
using ModelContextProtocol;

namespace EtabsMcp;

/// <summary>A long operation. Work holds its result or failure.</summary>
public sealed class EtabsJob(string name, Task<object?> work)
{
    public string Name => name;
    public Task<object?> Work => work;
    public DateTime Started { get; } = DateTime.Now;
    public DateTime? Finished { get; internal set; }
    public string? Step { get; internal set; }
}

/// <param name="Step">What a running job is doing now, when it has several parts.</param>
public record JobProgress<T>(string State, DateTime Started, double Seconds, string? Step, T? Result, string? Error) where T : class;

/// <summary>
/// Runs every ETABS call, one at a time, on a single STA thread. Each Claude session starts its own server,
/// so a named mutex also keeps separate servers from changing each other's load case selection mid-read.
/// </summary>
public sealed class EtabsGateway : IDisposable
{
    private readonly BlockingCollection<Action> _queue = [];
    private readonly Func<IEtabsSession> _connect;
    private readonly TimeSpan _timeout;
    private readonly Lock _jobLock = new();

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

    public EtabsJob? LastJob { get; private set; }

    /// <summary>Starts an operation that may outlast the timeout. Other calls are refused until it ends.</summary>
    public EtabsJob StartJob<T>(string name, Func<IEtabsSession, T> operation)
    {
        lock (_jobLock)
        {
            ThrowIfJobRunning();
            var done = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var job = new EtabsJob(name, done.Task);
            _queue.Add(() =>
            {
                try
                {
                    var result = operation(_connect());
                    job.Finished = DateTime.Now;
                    done.SetResult(result);
                }
                catch (Exception e)
                {
                    job.Finished = DateTime.Now;
                    done.SetException(e);
                }
            });
            return LastJob = job;
        }
    }

    /// <summary>Called by a job to say what it is doing.</summary>
    public void Report(string step)
    {
        // Taking the lock makes sure LastJob is already the job that is calling.
        lock (_jobLock) LastJob!.Step = step;
    }

    /// <summary>Waits for the last job of this name to end, but no longer than asked.</summary>
    public async Task<JobProgress<T>> WaitForJob<T>(string name, int waitSeconds, CancellationToken ct) where T : class
    {
        if (waitSeconds is < 0 or > 50) throw new McpException("waitSeconds must be between 0 and 50.");
        var job = LastJob is { } last && last.Name == name ? last : throw new McpException($"The last job started from this session was not a {name}.");
        await Task.WhenAny(job.Work, Task.Delay(TimeSpan.FromSeconds(waitSeconds), ct));
        ct.ThrowIfCancellationRequested();
        var seconds = Math.Round(((job.Finished ?? DateTime.Now) - job.Started).TotalSeconds, 1);
        if (!job.Work.IsCompleted) return new JobProgress<T>("running", job.Started, seconds, job.Step, null, null);
        return job.Work.IsFaulted
            ? new JobProgress<T>("failed", job.Started, seconds, null, null, job.Work.Exception!.GetBaseException().Message)
            : new JobProgress<T>("finished", job.Started, seconds, null, (T)job.Work.Result!, null);
    }

    private void ThrowIfJobRunning()
    {
        if (LastJob is { Work.IsCompleted: false } job)
            throw new McpException($"ETABS is busy: the {job.Name} started at {job.Started:HH:mm:ss} is still running. Call {job.Name}_status and wait for it to end.");
    }

    /// <summary>Attaches to ETABS and runs <paramref name="operation"/>. Failures become readable MCP errors.</summary>
    public async Task<T> RunAsync<T>(Func<IEtabsSession, T> operation, CancellationToken cancellationToken = default)
    {
        ThrowIfJobRunning();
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
                $"ETABS did not answer within {_timeout.TotalSeconds:0} seconds. It may be busy, for example with an analysis from another Claude session, or have a dialog open. " +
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
