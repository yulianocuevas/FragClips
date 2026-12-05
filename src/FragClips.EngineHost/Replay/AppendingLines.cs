using System.Text;
namespace FragClips.EngineHost.Replay;

/// <summary>Reads only new complete UTF-8 lines. Incomplete publication is retried next poll.</summary>
internal sealed class AppendingLines
{
    private long position;
    public IReadOnlyList<string> Read(string path)
    {
        if(!File.Exists(path))return [];
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(file.Length<position)throw new InvalidDataException("El productor reinició su manifest dentro de la misma sesión.");
        var count=file.Length-position;
        if(count>1024*1024)throw new InvalidDataException("Demasiados datos de progreso pendientes.");
        if(count==0)return [];
        file.Position=position;var buffer=new byte[(int)count];var read=0;
        while(read<buffer.Length){var n=file.Read(buffer,read,buffer.Length-read);if(n==0)break;read+=n;}
        if(read==0)return [];
        var end=Array.LastIndexOf(buffer,(byte)'\n',read-1,read);
        if(end<0){if(read>32768)throw new InvalidDataException("Línea de progreso demasiado larga.");return [];}
        var text=Encoding.UTF8.GetString(buffer,0,end+1);position+=end+1;
        return text.Split('\n').SkipLast(1).Select(l=>l.TrimEnd('\r')).ToArray();
    }
}
