using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace Berry;

// Two distinct local channels. Explorer paths always go through the confirmation
// dialog. The command channel accepts only the bounded QuickCommand grammar.
internal sealed class ShellBridge : IDisposable
{
    const int Limit = 128 * 1024;
    static readonly UTF8Encoding Utf8 = new(false, true);
    readonly MainWindow window;
    readonly bool commands;
    readonly object gate = new();
    NamedPipeServerStream? active;
    volatile bool stopped;

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint id);
    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint id);

    static string Name(SecurityIdentifier user, bool commands)
    {
        using var process = Process.GetCurrentProcess();
        string channel = commands ? "Command" : "QuickSend";
        return $"ErSync.{channel}.1.{user.Value}.{process.SessionId}";
    }

    static bool SameProgram(uint id)
    {
        using var other = Process.GetProcessById(checked((int)id));
        using var self = Process.GetCurrentProcess();
        return other.SessionId == self.SessionId && string.Equals(other.MainModule?.FileName,
            self.MainModule?.FileName, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Forward(string[] paths)
    {
        try
        {
            var bytes = Utf8.GetBytes(string.Join("\0", paths));
            if (bytes.Length > Limit) return false;
            using var identity = WindowsIdentity.GetCurrent();
            using var pipe = new NamedPipeClientStream(".", Name(identity.User!, false), PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            pipe.Connect(6500); // Also allows time for a simultaneous first launch.
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint id) || !SameProgram(id)) return false;
            using var timeout = new Timer(_ => pipe.Dispose(), null, 3500, Timeout.Infinite);
            pipe.Write(BitConverter.GetBytes(bytes.Length), 0, 4);
            pipe.Write(bytes, 0, bytes.Length);
            return pipe.ReadByte() == 1;
        }
        catch (Exception) { return false; }
    }

    static void WriteFrame(PipeStream pipe, string text)
    {
        var bytes = Utf8.GetBytes(text);
        if (bytes.Length is < 1 or > Limit) throw new IOException("命令过长，请分批发送");
        pipe.Write(BitConverter.GetBytes(bytes.Length), 0, 4);
        pipe.Write(bytes, 0, bytes.Length);
    }

    internal static string Command(string[] args)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var pipe = new NamedPipeClientStream(".", Name(identity.User!, true), PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try { pipe.Connect(6500); }
        catch (TimeoutException) { throw new IOException("未连接到命令入口。请从托盘退出旧版蓝莓同步后重试。"); }
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint id) || !SameProgram(id))
            throw new IOException("运行中的蓝莓同步来自其他位置，请使用同一份程序。");
        using var timeout = new Timer(_ => pipe.Dispose(), null, 300000, Timeout.Infinite);
        WriteFrame(pipe, string.Join("\0", args));
        try { return Utf8.GetString(Read(pipe, BitConverter.ToInt32(Read(pipe, 4), 0))); }
        catch (Exception) { throw new IOException("未收到任务结果，请先查看快传历史或队列，避免重复发送。"); }
    }

    NamedPipeServerStream Open()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        return new NamedPipeServerStream(Name(user, commands), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 4096, 4096, acl);
    }

    static byte[] Read(PipeStream pipe, int count)
    {
        if (count is < 1 or > Limit) throw new InvalidDataException();
        var bytes = new byte[count];
        for (int offset = 0; offset < count;)
        {
            int read = pipe.Read(bytes, offset, count - offset);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
        return bytes;
    }

    internal ShellBridge(MainWindow target, bool commands = false)
    {
        window = target;
        this.commands = commands;
        active = Open();
        _ = Task.Run(Listen);
    }

    async Task Listen()
    {
        while (!stopped)
        {
            try
            {
                NamedPipeServerStream pipe;
                lock (gate)
                {
                    if (stopped) return;
                    pipe = active ??= Open();
                }
                using (pipe)
                {
                    await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                    using var timeout = new Timer(_ => pipe.Dispose(), null, 3000, Timeout.Infinite);
                    if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint id) || !SameProgram(id)) continue;
                    int length = BitConverter.ToInt32(Read(pipe, 4), 0);
                    string[] paths = Utf8.GetString(Read(pipe, length)).Split('\0');
                    if (commands)
                    {
                        timeout.Change(300000, Timeout.Infinite);
                        var reply = await window.Dispatcher.InvokeAsync(() => window.RunQuickCommand(paths)).Task.Unwrap().ConfigureAwait(false);
                        WriteFrame(pipe, reply);
                        continue;
                    }
                    if (!ShellMenu.Valid(paths)) continue;
                    _ = window.Dispatcher.BeginInvoke(new Action(() => { if (!stopped) window.QueueShell(paths); }));
                    pipe.WriteByte(1);
                }
            }
            catch (Exception) { if (!stopped) await Task.Delay(150).ConfigureAwait(false); }
            finally { lock (gate) active = null; }
        }
    }

    public void Dispose()
    {
        lock (gate) { stopped = true; active?.Dispose(); }
    }
}
