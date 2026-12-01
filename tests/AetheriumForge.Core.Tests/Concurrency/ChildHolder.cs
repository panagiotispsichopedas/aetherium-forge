using System.Diagnostics;
using System.Text;

namespace AetheriumForge.Core.Tests.Concurrency;

/// <summary>
/// A child process (Windows PowerShell) that takes a lock with the same OS primitives as the production code, signals that it holds it,
/// and holds it until stdin gets a line (graceful release) or the process is killed (crash).
/// </summary>
/// <remarks>
/// <para>The handshake is deterministic: the test creates a uniquely named manual-reset event before it starts the child, and the child
/// sets it only after the lock is taken. The test waits for that event, the child's exit or <see cref="ReadyTimeout"/>, whichever comes
/// first, and a failure names which one happened with the child's output.</para>
/// <para>Start-up is kept cheap and free of pipe stalls, because a cold Windows PowerShell on a busy CI runner was taking more than 30 s:
/// scripts use .NET types only (no cmdlets, so no module auto-loading or command discovery), <c>PSModulePath</c> is limited to the
/// built-in modules, progress output is off, and stdout and stderr are drained asynchronously so a full pipe can never block the child.</para>
/// </remarks>
internal sealed class ChildHolder : IDisposable
{
    /// <summary>How long a child may take to take its lock and signal; generous for cold starts on shared CI runners, but bounded.</summary>
    public static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(90);

    /// <summary>How long graceful exits and kills may take.</summary>
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(30);

    private readonly Process _process;
    private readonly StringBuilder _output = new();

    private ChildHolder(Process process) => _process = process;

    public int ProcessId => _process.Id;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Holds <paramref name="lockPath"/> like <c>ProjectLock</c> does (ReadWrite, share Read, delete on close).</summary>
    public static Task<ChildHolder> HoldProjectLockAsync(string lockPath) => StartAsync(ready =>
        $"$fs = [IO.FileStream]::new('{Escape(lockPath)}', [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::Read, 1, [IO.FileOptions]::DeleteOnClose); "
        + "$b = [Text.Encoding]::UTF8.GetBytes(\"pid=$PID`nprocess=powershell`nowner=test holder`nstarted=2026-01-01T00:00:00.0000000+00:00`n\"); "
        + "$fs.Write($b, 0, $b.Length); $fs.Flush(); "
        + $"{ready} [void][Console]::In.ReadLine(); $fs.Dispose()");

    /// <summary>Owns the named mutex (and optionally writes a GPU owner file).</summary>
    public static Task<ChildHolder> HoldMutexAsync(string mutexName, string? ownerFile = null) => StartAsync(ready =>
        $"$m = [Threading.Mutex]::new($false, '{Escape(mutexName)}'); [void]$m.WaitOne(); "
        + (ownerFile is null ? string.Empty : $"[IO.File]::WriteAllText('{Escape(ownerFile)}', \"pid=$PID`nprocess=powershell`nowner=test holder`nstarted=2026-01-01T00:00:00.0000000+00:00`npurpose=a calibration`n\"); ")
        + $"{ready} [void][Console]::In.ReadLine(); $m.ReleaseMutex(); $m.Dispose()");

    /// <summary>Creates (without owning) the named mutex, as a running app instance does.</summary>
    public static Task<ChildHolder> CreateMutexAsync(string mutexName) => StartAsync(ready =>
        $"$m = [Threading.Mutex]::new($false, '{Escape(mutexName)}'); "
        + $"{ready} [void][Console]::In.ReadLine(); $m.Dispose()");

    /// <summary>Runs a script and returns its trimmed standard output.</summary>
    public static async Task<string> RunAsync(string script)
    {
        using var process = Start(script);
        try
        {
            var errors = process.StandardError.ReadToEndAsync(Ct);
            var output = await process.StandardOutput.ReadToEndAsync(Ct).WaitAsync(ReadyTimeout, Ct);
            await process.WaitForExitAsync(Ct).WaitAsync(ExitTimeout, Ct);
            await errors.WaitAsync(ExitTimeout, Ct);
            return output.Trim();
        }
        catch
        {
            // A timed-out or cancelled child must not outlive the test holding its pipes.
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }
    }

    public static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    /// <summary>Releases gracefully and waits for the child to exit.</summary>
    public async Task ReleaseAsync()
    {
        await _process.StandardInput.WriteLineAsync().ConfigureAwait(false);
        await _process.StandardInput.FlushAsync(Ct).ConfigureAwait(false);
        await _process.WaitForExitAsync(Ct).WaitAsync(ExitTimeout, Ct).ConfigureAwait(false);
    }

    /// <summary>Kills the child (a crash) and waits for it to exit.</summary>
    public async Task KillAsync()
    {
        _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync(Ct).WaitAsync(ExitTimeout, Ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(10_000);
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }

        _process.Dispose();
    }

    private static async Task<ChildHolder> StartAsync(Func<string, string> buildScript)
    {
        var eventName = $@"Local\AetheriumForge.Tests.ChildReady.{Guid.NewGuid():N}";
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
        var signal = $"$r = [Threading.EventWaitHandle]::OpenExisting('{Escape(eventName)}'); [void]$r.Set(); $r.Dispose();";

        var signalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ThreadPool.RegisterWaitForSingleObject(ready, (_, _) => signalled.TrySetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
        var started = Stopwatch.StartNew();
        var process = Start(buildScript(signal));
        var holder = new ChildHolder(process);
        try
        {
            holder.DrainOutput();
            var exited = process.WaitForExitAsync(Ct);
            var first = await Task.WhenAny(signalled.Task, exited, Task.Delay(ReadyTimeout, Ct)).ConfigureAwait(false);
            if (first == signalled.Task)
            {
                return holder;
            }

            Ct.ThrowIfCancellationRequested();
            var reason = first == exited
                ? $"exited with code {process.ExitCode} after {started.Elapsed.TotalSeconds:F1} s without signalling"
                : $"did not signal within {ReadyTimeout.TotalSeconds:F0} s (still running)";
            throw new TimeoutException($"The child PowerShell (PID {process.Id}) {reason}. Output: {holder.CapturedOutput()}");
        }
        catch
        {
            holder.Dispose();
            throw;
        }
        finally
        {
            // Wait until no callback can still run, because the event is disposed when this method returns.
            using var unregistered = new ManualResetEvent(false);
            if (registration.Unregister(unregistered))
            {
                unregistered.WaitOne();
            }
        }
    }

    private static Process Start(string script)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        // Only the built-in modules: the scripts need none, and runner images ship many modules that slow down a first command lookup.
        info.Environment["PSModulePath"] = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");
        info.ArgumentList.Add("-NoLogo");
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-ExecutionPolicy");
        info.ArgumentList.Add("Bypass");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add($"$ProgressPreference = 'SilentlyContinue'; $ErrorActionPreference = 'Stop'; {script}");
        return Process.Start(info) ?? throw new InvalidOperationException("powershell.exe did not start.");
    }

    /// <summary>Reads stdout and stderr in the background, so the child never blocks on a full pipe; kept for failure messages.</summary>
    private void DrainOutput()
    {
        _process.OutputDataReceived += (_, e) => Append("out", e.Data);
        _process.ErrorDataReceived += (_, e) => Append("err", e.Data);
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    private void Append(string stream, string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_output)
        {
            _output.Append(stream).Append(": ").AppendLine(line);
        }
    }

    private string CapturedOutput()
    {
        lock (_output)
        {
            return _output.Length == 0 ? "(none)" : _output.ToString().TrimEnd();
        }
    }
}
