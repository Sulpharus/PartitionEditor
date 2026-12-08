using System.Collections.ObjectModel;

namespace PartitionEditor.Core;

/// <summary>
/// Holds queued operations. The UI shows <see cref="Preview"/> — the disk as it will look after
/// applying — so the user can review everything before a single byte is written.
/// </summary>
public sealed class OperationQueue
{
    public ObservableCollection<PendingOperation> Items { get; } = [];
    public event Action? Changed;

    private List<DiskModel> _real = [];

    public void SetRealDisks(List<DiskModel> disks)
    {
        _real = disks;
        Changed?.Invoke();
    }

    private SimContext NewContext()
    {
        var ctx = new SimContext();
        try
        {
            foreach (var d in DriveInfo.GetDrives()) ctx.UsedLetters.Add(char.ToUpperInvariant(d.Name[0]));
        }
        catch { }
        foreach (var p in _real.SelectMany(d => d.Partitions))
            if (p.DriveLetter is { } l) ctx.UsedLetters.Add(l);
        return ctx;
    }

    /// <summary>Simulates the queue on copies of the disks. Throws if any operation is invalid.</summary>
    private Dictionary<int, DiskModel> Simulate(IEnumerable<PendingOperation> ops)
    {
        var ctx = NewContext();
        var sim = _real.ToDictionary(d => d.Number, d => d.Clone());
        foreach (var op in ops)
        {
            if (!sim.TryGetValue(op.DiskNumber, out var d))
                throw new InvalidOperationPlanException($"Disk {op.DiskNumber} is no longer present.");
            op.Simulate(d, ctx);
        }
        return sim;
    }

    public DiskModel Preview(DiskModel real)
    {
        try
        {
            var sim = Simulate(Items);
            return sim.TryGetValue(real.Number, out var d) ? d : real;
        }
        catch
        {
            // A refresh can invalidate earlier plans (e.g. a USB stick was removed). Show the real disk.
            return real;
        }
    }

    public HashSet<char> PreviewUsedLetters()
    {
        var ctx = NewContext();
        try
        {
            var sim = _real.ToDictionary(d => d.Number, d => d.Clone());
            foreach (var op in Items) if (sim.TryGetValue(op.DiskNumber, out var d)) op.Simulate(d, ctx);
        }
        catch { }
        return ctx.UsedLetters;
    }

    /// <summary>Validates and adds. Throws <see cref="InvalidOperationPlanException"/> with a user-readable reason.</summary>
    public void Add(PendingOperation op)
    {
        Simulate(Items.Append(op));
        Items.Add(op);
        Changed?.Invoke();
    }

    public void Undo()
    {
        if (Items.Count == 0) return;
        Items.RemoveAt(Items.Count - 1);
        Changed?.Invoke();
    }

    public void Remove(PendingOperation op)
    {
        var rest = Items.Where(o => o != op).ToList();
        Simulate(rest); // throws if later operations depended on this one
        Items.Remove(op);
        Changed?.Invoke();
    }

    public void Clear()
    {
        Items.Clear();
        Changed?.Invoke();
    }

    /// <summary>Re-checks the whole queue against the current real disks. Returns the error, or null if fine.</summary>
    public string? Validate()
    {
        try { Simulate(Items); return null; }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Runs every operation in order and stops at the first failure. Successful operations are removed from the queue.</summary>
    public (int Done, Exception? Error) Execute(StorageService storage, Action<string> log)
    {
        var ctx = new ExecContext(storage, log);
        int done = 0;
        foreach (var op in Items.ToList())
        {
            log($"[{done + 1}/{Items.Count + done}] {op.Display}");
            try
            {
                op.Execute(ctx);
                done++;
                if (System.Windows.Application.Current is { } app) app.Dispatcher.Invoke(() => Items.Remove(op));
                else Items.Remove(op);
                log("  OK");
            }
            catch (Exception ex)
            {
                log("  FAILED: " + ex.Message);
                return (done, ex);
            }
        }
        return (done, null);
    }
}
