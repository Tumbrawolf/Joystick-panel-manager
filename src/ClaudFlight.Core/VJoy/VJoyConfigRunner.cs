using System.ComponentModel;
using System.Diagnostics;

namespace ClaudFlight.Core.VJoy;

/// <summary>What running vJoyConfig did: Cancelled when the user said no to the administrator
/// prompt; Log is everything it printed (empty if it couldn't be read back).</summary>
public sealed record VJoyConfigResult(bool Cancelled, int ExitCode, string Log);

/// <summary>Runs vJoy's own setup tool (vJoyConfig.exe). vJoy keeps its device setup in a protected
/// part of Windows, so the tool has to run as administrator: all the commands go in one elevated
/// run, so Windows asks once.</summary>
public static class VJoyConfigRunner
{
    private const int ErrorCancelled = 1223;

    public static async Task<VJoyConfigResult> RunElevatedAsync(string toolPath, IReadOnlyList<string> commands)
    {
        var log = Path.Combine(Path.GetTempPath(), $"ClaudFlight-vJoyConfig-{Guid.NewGuid():N}.log");
        // Each command's input is empty (< nul), so a question from the tool can't leave it waiting
        // for an answer nobody can give in a hidden window.
        var script = string.Join(" & ", commands.Select(c => $"\"{toolPath}\" {c} < nul >> \"{log}\" 2>&1"));
        var start = new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        int exitCode;
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("vJoyConfig didn't start.");
            await process.WaitForExitAsync().ConfigureAwait(false);
            exitCode = process.ExitCode;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ErrorCancelled)
        {
            return new VJoyConfigResult(true, -1, "");
        }

        var text = "";
        try
        {
            if (File.Exists(log))
            {
                text = await File.ReadAllTextAsync(log).ConfigureAwait(false);
                File.Delete(log);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the result check matters more */ }
        return new VJoyConfigResult(false, exitCode, text.Trim());
    }
}
