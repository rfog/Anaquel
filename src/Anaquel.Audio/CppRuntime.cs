using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Anaquel.Audio;

/// <summary>
/// The Visual C++ runtime whisper.cpp needs. Whisper.net 1.9.1's native DLLs are built with Visual C++ 14.44, and since 14.40
/// std::mutex has a constexpr constructor that an older msvcp140.dll does not understand: whisper_init crashes inside it with an
/// AccessViolation, which .NET cannot catch, so the whole program closes. The x64 package carries 14.44 next to Anaquel.exe;
/// loading it by full path before Whisper makes every later "msvcp140.dll" import resolve to it, whatever System32 has.
/// </summary>
public static class CppRuntime
{
    static readonly Version Minimum = new Version(14, 40);
    static readonly string[] Libraries = { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll" };
    static readonly object Gate = new object();
    static string _checked;

    /// <summary>Throws with a plain message instead of letting Whisper bring the program down. Cheap after the first call.</summary>
    public static void EnsureUsable(Action<string> log)
    {
        lock (Gate)
        {
            if (_checked != null) return;

            // A copy already loaded wins over ours by name, so ours only goes in when nobody loaded one yet
            if (GetModuleHandle("msvcp140.dll") == IntPtr.Zero)
            {
                var folder = AppDomain.CurrentDomain.BaseDirectory;
                foreach (var name in Libraries)
                {
                    var local = Path.Combine(folder, name);
                    if (File.Exists(local)) LoadLibrary(local);
                }
            }

            var handle = GetModuleHandle("msvcp140.dll");
            if (handle == IntPtr.Zero) handle = LoadLibrary("msvcp140.dll");
            if (handle == IntPtr.Zero)
                throw new InvalidOperationException("Falta la biblioteca de C++ de Visual Studio (msvcp140.dll), que necesita Whisper. " + Advice);

            var path = ModulePath(handle);
            var info = FileVersionInfo.GetVersionInfo(path);
            var version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
            if (version < Minimum)
                throw new InvalidOperationException(
                    "La biblioteca de C++ de Visual Studio es demasiado antigua para Whisper (" + path + ", versión " + version +
                    "; hace falta la 14.40 o posterior). " + Advice);

            _checked = path + " (" + version + ")";
            log?.Invoke("Biblioteca de C++: " + _checked);
        }
    }

    static string Advice =>
        "Instala el redistribuible actual de Visual C++ (" +
        (RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? "https://aka.ms/vs/17/release/vc_redist.arm64.exe"
            : "https://aka.ms/vs/17/release/vc_redist.x64.exe") +
        ") y vuelve a abrir Anaquel.";

    static string ModulePath(IntPtr module)
    {
        var buffer = new char[1024];
        var length = GetModuleFileName(module, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : "msvcp140.dll";
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibrary(string path);

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string name);

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    static extern int GetModuleFileName(IntPtr module, [Out] char[] buffer, int size);
}
