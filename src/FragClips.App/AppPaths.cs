using System.IO;
using System.Text.Json;
namespace FragClips.App;

internal sealed record AppPaths(string Root,string Ffmpeg,string Native,string DataDirectory,string DefaultClips,bool IsDiagnostic=false)
{
    public static AppPaths Resolve()
    {
        var baseDirectory=Path.GetFullPath(AppContext.BaseDirectory);var layoutPath=Path.Combine(baseDirectory,"runtime-layout.json");
        if(!File.Exists(layoutPath))for(var directory=new DirectoryInfo(baseDirectory);directory is not null;directory=directory.Parent)
        {
            var lockPath=Path.Combine(directory.FullName,"tooling.lock.json");if(!File.Exists(lockPath))continue;
            using var tooling=JsonDocument.Parse(File.ReadAllText(lockPath));var root=directory.FullName;
            return new(root,Path.Combine(root,".tools","ffmpeg",tooling.RootElement.GetProperty("ffmpeg").GetProperty("directory").GetString()!,"bin","ffmpeg.exe"),
                Path.Combine(root,"artifacts","native",
#if DEBUG
                    "Debug",
#else
                    "Release",
#endif
                    "FragClips.CaptureNative.exe"),Path.Combine(root,"artifacts","appdata"),Path.Combine(root,"artifacts","desktop-clips"));
        }
        if(!File.Exists(layoutPath) || new FileInfo(layoutPath).Length>65536)throw new InvalidOperationException("Instalación incompleta. Falta runtime-layout.json.");
        using var layout=JsonDocument.Parse(File.ReadAllText(layoutPath));
        if(layout.RootElement.GetProperty("version").GetInt32()!=1)throw new InvalidDataException("Versión de instalación desconocida.");
        string Owned(string key)
        {
            var relative=layout.RootElement.GetProperty(key).GetString()??throw new InvalidDataException("Ruta vacía.");
            var full=Path.GetFullPath(Path.Combine(baseDirectory,relative));
            if(Path.IsPathFullyQualified(relative)||!full.StartsWith(baseDirectory.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!File.Exists(full))
                throw new InvalidDataException("Componente de instalación ausente o fuera del paquete.");return full;
        }
        return new(baseDirectory,Owned("ffmpeg"),Owned("native"),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FragClips"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"FragClips"));
    }
}
