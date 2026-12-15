using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using CubeLauncher.Core;

namespace CubeLauncher.Platform;

/// <summary>
/// OS-backed secret storage: Windows Credential Manager on Windows,
/// macOS Keychain (via the `security` tool) on macOS. Secrets never see json.
/// </summary>
public sealed class SystemCredentialStore : ICredentialStore
{
    private const string TargetPrefix = "CubeLauncher:";

    public void Set(string key, string secret)
    {
        if (OperatingSystem.IsWindows()) WindowsSet(TargetPrefix + key, secret);
        else if (OperatingSystem.IsMacOS()) MacSet(key, secret);
        else throw new PlatformNotSupportedException("该平台没有密钥库实现。");
    }

    public string? Get(string key)
    {
        if (OperatingSystem.IsWindows()) return WindowsGet(TargetPrefix + key);
        if (OperatingSystem.IsMacOS()) return MacGet(key);
        throw new PlatformNotSupportedException("该平台没有密钥库实现。");
    }

    public void Delete(string key)
    {
        if (OperatingSystem.IsWindows()) WindowsDelete(TargetPrefix + key);
        else if (OperatingSystem.IsMacOS()) MacDelete(key);
    }

    // ---------------- Windows Credential Manager (generic credentials) ----------------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref CREDENTIAL credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern void CredFree(IntPtr buffer);

    private const uint CRED_TYPE_GENERIC = 1;
    private const uint CRED_PERSIST_LOCAL_MACHINE = 2;

    // Windows 凭据管理器单条上限 2560 字节。微软的 refresh token 很长，按 UTF-16 存会超限，
    // 所以改用 UTF-8，仍然超过就拆成多条（第一条以 "CHUNKS:n|" 开头）。
    private const int MaxChunkChars = 1800;

    private static string ChunkTarget(string target, int i) => i == 0 ? target : $"{target}#{i}";

    private static void WindowsSet(string target, string secret)
    {
        WindowsDelete(target); // 先清掉旧的分片，避免新旧长度不同留下残片
        if (secret.Length <= MaxChunkChars)
        {
            WindowsSetRaw(target, secret);
            return;
        }
        var parts = new List<string>();
        for (var i = 0; i < secret.Length; i += MaxChunkChars)
            parts.Add(secret.Substring(i, Math.Min(MaxChunkChars, secret.Length - i)));
        WindowsSetRaw(target, $"CHUNKS:{parts.Count}|" + parts[0]);
        for (var i = 1; i < parts.Count; i++) WindowsSetRaw(ChunkTarget(target, i), parts[i]);
    }

    private static void WindowsSetRaw(string target, string secret)
    {
        var blob = Encoding.UTF8.GetBytes(secret);
        var handle = Marshal.AllocHGlobal(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, handle, blob.Length);
            var cred = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC,
                TargetName = target,
                CredentialBlob = handle,
                CredentialBlobSize = (uint)blob.Length,
                Persist = CRED_PERSIST_LOCAL_MACHINE,
                UserName = Environment.UserName,
            };
            if (!CredWrite(ref cred, 0))
                throw new InvalidOperationException($"写入 Windows 凭据管理器失败 (错误 {Marshal.GetLastWin32Error()})");
        }
        finally
        {
            // Wipe the secret copy before releasing unmanaged memory.
            var zeros = new byte[blob.Length];
            Marshal.Copy(zeros, 0, handle, zeros.Length);
            Marshal.FreeHGlobal(handle);
        }
    }

    private static string? WindowsGet(string target)
    {
        var first = WindowsGetRaw(target);
        if (first is null || !first.StartsWith("CHUNKS:", StringComparison.Ordinal)) return first;
        var bar = first.IndexOf('|');
        if (bar < 0 || !int.TryParse(first.AsSpan(7, bar - 7), out var count)) return null;
        var sb = new StringBuilder(first[(bar + 1)..]);
        for (var i = 1; i < count; i++)
        {
            var part = WindowsGetRaw(ChunkTarget(target, i));
            if (part is null) return null; // 缺片：当作没有，让上层要求重新登录
            sb.Append(part);
        }
        return sb.ToString();
    }

    private static string? WindowsGetRaw(string target)
    {
        if (!CredRead(target, CRED_TYPE_GENERIC, 0, out var ptr)) return null;
        try
        {
            var cred = Marshal.PtrToStructure<CREDENTIAL>(ptr);
            if (cred.CredentialBlob == IntPtr.Zero || cred.CredentialBlobSize == 0) return null;
            var bytes = new byte[cred.CredentialBlobSize];
            Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CredFree(ptr);
        }
    }

    private static void WindowsDelete(string target)
    {
        var first = WindowsGetRaw(target);
        CredDelete(target, CRED_TYPE_GENERIC, 0); // best effort
        if (first is not null && first.StartsWith("CHUNKS:", StringComparison.Ordinal))
        {
            var bar = first.IndexOf('|');
            if (bar > 0 && int.TryParse(first.AsSpan(7, bar - 7), out var count))
                for (var i = 1; i < count; i++) CredDelete(ChunkTarget(target, i), CRED_TYPE_GENERIC, 0);
        }
    }

    // ---------------- macOS Keychain via the `security` CLI ----------------

    private static (int Exit, string Out, string Err) RunSecurity(params string[] args)
    {
        var psi = new ProcessStartInfo("/usr/bin/security", args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit(15_000);
        return (p.ExitCode, stdout.Trim(), stderr.Trim());
    }

    private static void MacSet(string key, string secret)
    {
        MacDelete(key); // add-generic-password fails on duplicates; update in place
        var (exit, _, err) = RunSecurity("add-generic-password", "-a", key, "-s", "CubeLauncher",
            "-w", secret, "-T", "");
        if (exit != 0) throw new InvalidOperationException($"写入 macOS 钥匙串失败: {err}");
    }

    private static string? MacGet(string key)
    {
        var (exit, stdout, _) = RunSecurity("find-generic-password", "-a", key, "-s", "CubeLauncher", "-w");
        return exit == 0 ? stdout : null;
    }

    private static void MacDelete(string key)
    {
        RunSecurity("delete-generic-password", "-a", key, "-s", "CubeLauncher"); // best effort
    }
}
