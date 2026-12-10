using StudySender.Core.Config;

namespace StudySender.Core.Transfer;

/// <summary>Perzistentná fronta: berie úlohy v stave „Čaká“ a spúšťa ich paralelne (bez limitu). Po reštarte obnoví rozpracované.</summary>
public sealed class JobRunner(ConfigStore config, TransferEngine engine, Func<JobRow, TransferOutcome, Task>? onFinished = null)
{
    private readonly Dictionary<long, CancellationTokenSource> _running = new();
    private readonly object _gate = new();
    private readonly SemaphoreSlim _wake = new(0);

    public void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    public async Task LoopAsync(CancellationToken stop)
    {
        config.RequeueInterrupted();
        while (!stop.IsCancellationRequested)
        {
            JobRow? next;
            while ((next = config.NextWaiting()) is not null && !stop.IsCancellationRequested)
            {
                var job = next;   // vlastná kópia pre úlohu (zachytávanie premennej cyklu)
                config.UpdateJob(job.Id, "Prebieha", 0, 0, "Spúšťam prenos", false);
                var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
                lock (_gate) _running[job.Id] = cts;
                _ = Task.Run(() => RunOne(job, cts), CancellationToken.None);
            }
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(2), stop); } catch (OperationCanceledException) { }
        }
    }

    public bool Cancel(long id)
    {
        lock (_gate) { if (_running.TryGetValue(id, out var c)) { c.Cancel(); return true; } }
        return false;
    }

    private async Task RunOne(JobRow job, CancellationTokenSource cts)
    {
        TransferOutcome outcome;
        try
        {
            outcome = await engine.RunAsync(job, (st, total, sent, msg) => config.UpdateJob(job.Id, st, total, sent, msg, false), cts.Token);
        }
        catch (Exception ex) { outcome = new TransferOutcome(false, "Neočakávaná chyba: " + ex.GetType().Name, 0, 0); }
        finally { lock (_gate) _running.Remove(job.Id); cts.Dispose(); }

        config.UpdateJob(job.Id, outcome.Ok ? "Hotovo" : "Chyba", outcome.Total, outcome.Sent, outcome.Message, true);
        var ai = config.InstanceById(job.InstanceId)?.Kind == ServiceKind.Ai;   // [ZMENA 0.8.0 AI] vlastné akcie v denníku
        config.Audit(job.User, ai ? (outcome.Ok ? "odoslanie-ai" : "odoslanie-ai-chyba") : (outcome.Ok ? "odoslanie" : "odoslanie-chyba"), job.InstanceId, $"AE {job.RecipientAe} · {outcome.Message}");
        if (onFinished is not null) { try { await onFinished(config.Job(job.Id)!, outcome); } catch { /* notifikácia nesmie zhodiť frontu */ } }
    }
}
