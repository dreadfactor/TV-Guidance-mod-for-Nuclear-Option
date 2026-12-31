using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using BepInEx;

namespace TVGuidance;

internal static class NativeRenderer
{
    [DllImport("kernel32", EntryPoint = "LoadLibraryW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string path);
    [DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int PipelineFactory(IntPtr scene, IntPtr mask, IntPtr effects, out IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr CallbackFactory();

    private static readonly IntPtr Module = Load();
    internal static readonly PipelineFactory CreatePipeline = Export<PipelineFactory>("CreateThermalPipeline");
    internal static readonly CallbackFactory Callback = Export<CallbackFactory>("Callback");

    private static IntPtr Load()
    {
        var assembly = typeof(Plugin).Assembly;
        var directory = Path.Combine(Paths.CachePath, "ThermalCamera", assembly.ManifestModule.ModuleVersionId.ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "ThermalD3D11.dll");
        if (!File.Exists(path))
        {
            var temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var input = assembly.GetManifestResourceStream("Thermal.Native") ?? throw new InvalidOperationException("Embedded thermal renderer is missing."))
                using (var output = File.Create(temporary)) input.CopyTo(output);
                try { File.Move(temporary, path); }
                catch (IOException) when (File.Exists(path)) { }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        var module = LoadLibrary(path);
        return module != IntPtr.Zero ? module : throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot load the embedded thermal renderer: " + path);
    }

    private static T Export<T>(string name) where T : Delegate
    {
        var address = GetProcAddress(Module, name);
        return address != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<T>(address) : throw new EntryPointNotFoundException(name);
    }
}
