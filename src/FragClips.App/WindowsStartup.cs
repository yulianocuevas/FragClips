using System.Diagnostics;
using Microsoft.Win32;

namespace FragClips.App;

/// <summary>
/// Manages per-user Windows login auto-start (HKCU\...\Run) with the --background flag so FragClips
/// waits silently in the system tray for games without requiring admin privileges or kernel hooks.
/// </summary>
internal static class WindowsStartup
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "FragClips";

    internal static string BuildCommand(string processPath, string assemblyPath)
    {
        static string Quote(string path)
        {
            if (!System.IO.Path.IsPathFullyQualified(path) || path.IndexOfAny(['"', '\r', '\n', '\0']) >= 0)
                throw new ArgumentException("Ruta de inicio inválida.");
            return $"\"{path}\"";
        }
        var host = Quote(processPath);
        return System.IO.Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? $"{host} {Quote(assemblyPath)} --background"
            : $"{host} --background";
    }

    // Only migrate the exact broken command produced by older dotnet-hosted development builds.
    public static void RepairLegacyRegistration()
    {
        var processPath = Environment.ProcessPath;
        if (processPath is null || !System.IO.Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (string.Equals(key?.GetValue(ValueName) as string, $"\"{processPath}\" --background", StringComparison.OrdinalIgnoreCase))
                key!.SetValue(ValueName, BuildCommand(processPath, typeof(App).Assembly.Location), RegistryValueKind.String);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static (bool Ok, string Message) SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
                return (false, "No se pudo abrir la clave de inicio de Windows para este usuario.");

            if (enabled)
            {
                var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(exe) || !System.IO.File.Exists(exe))
                    return (false, "No se pudo determinar la ruta del ejecutable de FragClips.");
                key.SetValue(ValueName, BuildCommand(exe, typeof(App).Assembly.Location), RegistryValueKind.String);
                return (true, "FragClips se iniciará en segundo plano al encender Windows.");
            }

            if (key.GetValue(ValueName) is not null)
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            return (true, "Inicio automático con Windows desactivado.");
        }
        catch (Exception ex)
        {
            return (false, "No se pudo cambiar el inicio automático: " + ex.Message);
        }
    }
}
