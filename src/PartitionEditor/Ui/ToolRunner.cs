using PartitionEditor.Core;

namespace PartitionEditor.Ui;

/// <summary>Runs a Windows console tool (chkdsk, defrag, convert…) inside a cancellable progress dialog.</summary>
public static class ToolRunner
{
    /// <param name="fallback">Runs instead when the tool cannot be started at all (e.g. a security policy blocks chkdsk.exe);
    /// gets a log callback and returns a summary line.</param>
    /// <param name="stdin">Canned answers to the tool's prompts. Default "N" (chkdsk's "schedule at next restart?").</param>
    /// <param name="after">Runs on the UI thread once the dialog closes (e.g. refresh the disk list).</param>
    public static void Run(string title, string exe, string args, Func<Action<string>, string>? fallback = null, string stdin = "N", Action? after = null)
    {
        ProgressDialog.Run(title, true, (dlg, _, ct) =>
        {
            if (fallback != null && !ConsoleTool.CanStart(exe))
            {
                dlg.AppendLog($"{exe} could not be started on this PC (blocked by a policy or security software).");
                dlg.AppendLog("Using Windows' storage service instead (same check engine, no separate program).");
                dlg.AppendLog(fallback(dlg.AppendLog));
                return;
            }
            int code = ConsoleTool.Run(exe, args, dlg.AppendLog, ct, stdin);
            dlg.AppendLog($"[{exe} exited with code {code}]");
        });
        after?.Invoke();
    }
}
