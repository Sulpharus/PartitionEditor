using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PartitionEditor.Core;

/// <summary>Runs a Windows console tool (chkdsk, convert, bcdboot, reagentc…) headless, streaming its output.</summary>
public static class ConsoleTool
{
    /// <param name="stdin">Canned answers for prompts, one per line, so the tool never waits for a keyboard.</param>
    /// <returns>The exit code.</returns>
    public static int Run(string exe, string args, Action<string> log, CancellationToken ct = default, string stdin = "N")
    {
        var oem = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = oem, StandardErrorEncoding = oem,
            // Elevated processes can't see the user's mapped drives, so never inherit a possibly-mapped working directory.
            WorkingDirectory = Environment.SystemDirectory,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + exe);
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data.TrimEnd('\r')); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        foreach (var line in stdin.Split('\n')) p.StandardInput.WriteLine(line);
        p.StandardInput.Close();
        while (!p.WaitForExit(250))
        {
            if (ct.IsCancellationRequested) { try { p.Kill(true); } catch { } ct.ThrowIfCancellationRequested(); }
        }
        p.WaitForExit();
        return p.ExitCode;
    }

    /// <summary>False when the program can't be launched at all (blocked by policy or security software).</summary>
    public static bool CanStart(string exe)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, "/?")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Environment.SystemDirectory,
            });
            if (p == null) return false;
            if (!p.WaitForExit(5000)) try { p.Kill(true); } catch { }
            return true;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
