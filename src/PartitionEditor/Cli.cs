using System.Runtime.InteropServices;
using System.Text;
using PartitionEditor.Core;

namespace PartitionEditor;

/// <summary>
/// Headless mode for scripts:
///   PartitionEditor.exe --list
///   PartitionEditor.exe --shrink-info C
///   PartitionEditor.exe --apply plan.json            (dry run: validates and prints the plan)
///   PartitionEditor.exe --apply plan.json --yes      (executes it)
/// Add  --out file.txt  to also write the output to a file (elevated runs have no console to print to).
/// Exit code 0 = success, 1 = invalid plan / failure, 2 = bad arguments.
/// </summary>
public static class Cli
{
    public static bool Handles(string[] args) => args.Any(a => a.ToLowerInvariant() is "--list" or "--apply" or "--shrink-info" or "--help-cli");

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);

    public static int Run(string[] args)
    {
        AttachConsole(-1); // print into the terminal we were started from, if any
        var sb = new StringBuilder();
        void W(string s = "") { sb.AppendLine(s); try { Console.WriteLine(s); } catch { } }
        string? Opt(string n) { int i = Array.FindIndex(args, a => a.Equals(n, StringComparison.OrdinalIgnoreCase)); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        bool Has(string n) => args.Any(a => a.Equals(n, StringComparison.OrdinalIgnoreCase));
        int code;
        try
        {
            W();
            if (Has("--list")) code = List(W);
            else if (Opt("--shrink-info") is { } v) code = ShrinkInfo(v, W);
            else if (Opt("--apply") is { } f) code = Apply(f, Has("--yes"), W);
            else { W(Help); code = 2; }
        }
        catch (Exception ex) { W("ERROR: " + ex.Message); code = 1; }
        if (Opt("--out") is { } o) File.WriteAllText(o, sb.ToString());
        return code;
    }

    private const string Help = """
        Partition Editor — command line
          --list                       disks and partitions
          --shrink-info <letter>       how far a volume can shrink, and what blocks it
          --apply <plan.json>          check a saved plan (Disks & Partitions › Save plan) and show it
          --apply <plan.json> --yes    run it
          --out <file>                 also write the output to a file
        """;

    private static int List(Action<string> w)
    {
        foreach (var d in App.Storage.GetDisks())
        {
            w($"Disk {d.Number}  {d.FriendlyName}  {Units.Format(d.Size)}  {d.StyleDisplay}  {d.BusType}{(d.IsProtected ? "  [running Windows]" : "")}{(d.IsOffline ? "  [offline]" : "")}");
            foreach (var p in d.Partitions.OrderBy(x => x.Offset))
                w($"   #{p.PartitionNumber,-3} {Units.Format(p.Offset),12} {Units.Format(p.Size),12}  {(p.DriveLetter is { } l ? l + ":" : "  "),-3} {p.FileSystemDisplay,-8} {p.TypeName,-22} {p.Label}  {p.FlagsDisplay}");
            foreach (var f in d.FreeRegions())
                w($"        {Units.Format(f.Offset),12} {Units.Format(f.Size),12}      unallocated");
            w("");
        }
        return 0;
    }

    private static int ShrinkInfo(string volume, Action<string> w)
    {
        char letter = char.ToUpperInvariant(volume.TrimEnd(':', '\\')[0]);
        var p = App.Storage.GetDisks().SelectMany(d => d.Partitions).FirstOrDefault(x => x.DriveLetter == letter)
                ?? throw new InvalidOperationException($"No partition with the letter {letter}:.");
        var asked = DateTime.Now;
        var (min, max) = App.Storage.GetSupportedSize(p.DiskNumber, p.Offset);
        long used = p.FreeBytes is { } f ? p.Size - f : -1;
        w($"{letter}:  size {Units.Format(p.Size)}, files {(used >= 0 ? Units.Format(used) : "?")}, can shrink to {Units.Format(min)}, can grow to {Units.Format(max)}");
        if (!ShrinkAnalysis.IsLimited(p, min)) { w("The shrink limit is close to the space the files use — nothing unusual blocks it."); return 0; }
        w("What stops a smaller size:");
        foreach (var b in ShrinkAnalysis.Explain(p, asked))
        {
            w($" • {b.What}");
            w($"     why: {b.Why}");
            w($"     fix: {b.Fix}");
        }
        return 0;
    }

    private static int Apply(string file, bool yes, Action<string> w)
    {
        var plan = PlanFile.Load(file);
        App.Queue.Clear();
        App.Queue.SetRealDisks(App.Storage.GetDisks());
        int n = 0;
        foreach (var op in plan.Operations)
        {
            n++;
            try { App.Queue.Add(op); }
            catch (Exception ex) { w($"Step {n} is invalid: {op.Display}\n   {ex.Message}"); return 1; }
        }
        w($"Plan: {plan.Operations.Count} step(s){(plan.Comment is { Length: > 0 } c ? " — " + c : "")}");
        foreach (var op in App.Queue.Items) w($"  {(op.DestroysData ? "!" : " ")} {op.Display}{(op.Detail is { Length: > 0 } dt ? "  (" + dt + ")" : "")}");
        if (!yes) { w("Dry run: nothing was changed. Add --yes to run it."); App.Queue.Clear(); return 0; }
        var (done, err) = App.Queue.Execute(App.Storage, s => w(s));
        w(err == null ? $"Done: {done} step(s) applied." : $"Stopped after {done} step(s): {err.Message}");
        return err == null ? 0 : 1;
    }
}
