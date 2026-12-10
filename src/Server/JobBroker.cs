using ProductionAgent;

namespace ProductionAgent.Server;

// Single company, one connector, bounded in-memory queue for the prototype.
// A restart expires pending work; no hidden persistence of ERP data.
public sealed class JobBroker
{
    private sealed class Entry(Job job)
    {
        public Job Job = job;
        public bool Claimed;
        public TaskCompletionSource<JobResult> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly object gate = new();
    private readonly Dictionary<Guid, Entry> entries = [];
    public DateTimeOffset? LastPoll { get; private set; }
    public DateTimeOffset? LastEntersoftPoll { get; private set; }
    public (Job Job, Task<JobResult> Result) Add(string operation, QueryScope scope, SavedQuery? query = null, string source = DataSources.Production)
    {
        lock (gate)
        {
            Prune();
            if (entries.Count >= 30) throw new InvalidOperationException("Queue full.");
            var job = new Job(Guid.NewGuid(), operation, scope, DateTimeOffset.UtcNow.AddSeconds(50), Guid.NewGuid(), query, DataSources.Normalize(source));
            var entry = new Entry(job);
            entries.Add(job.Id, entry);
            return (job, entry.Completion.Task);
        }
    }
    public Job? Claim(bool entersoftEnabled = false)
    {
        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            LastPoll = now;
            if (entersoftEnabled) LastEntersoftPoll = now;
            Prune();
            var entry = entries.Values.FirstOrDefault(e => !e.Claimed);
            if (entry is null) return null;
            entry.Claimed = true;
            return entry.Job;
        }
    }
    public bool Complete(Guid id, JobResult result)
    {
        lock (gate)
        {
            Prune();
            if (!entries.TryGetValue(id, out var entry) || !entry.Claimed || entry.Job.Lease != result.Lease || entry.Completion.Task.IsCompleted) return false;
            if ((result.Data is null ? 0 : 1) + (result.Table is null ? 0 : 1) + (string.IsNullOrWhiteSpace(result.Error) ? 0 : 1) != 1) throw new ArgumentException("Supply one result or error.");
            if (result.Table is not null)
            {
                var t=result.Table;
                if(entry.Job.Query is null || t.QueryId!=entry.Job.Query.Id || t.Revision!=entry.Job.Query.Revision || t.Scope!=entry.Job.Scope ||
                    t.Columns.Length <1 || t.Columns.Length > SavedQueryPolicy.MaxColumns || t.Types.Length!=t.Columns.Length || t.Rows.Count>SavedQueryPolicy.MaxRows || t.Rows.Any(r=>r.Length!=t.Columns.Length) ||
                    t.Rows.Sum(r=>r.Sum(c=>c?.Length ?? 0))>SavedQueryPolicy.MaxResultChars) throw new ArgumentException("Invalid query result.");
            }
            if(entry.Job.Query is not null && result.Data is not null) throw new ArgumentException("Wrong result type.");
            if (result.Data is not null)
            {
                Coverage.Validate(result.Data);
                if (result.Data.Scope != entry.Job.Scope) throw new ArgumentException("Result scope mismatch.");
            }
            return entry.Completion.TrySetResult(result);
        }
    }
    public void Remove(Guid id) { lock (gate) { entries.Remove(id); } }
    private void Prune()
    {
        foreach (var entry in entries.Values.Where(e => e.Job.ExpiresAt <= DateTimeOffset.UtcNow).ToList())
        {
            entry.Completion.TrySetCanceled();
            entries.Remove(entry.Job.Id);
        }
    }
}
