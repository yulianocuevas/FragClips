namespace FragClips.Core.Editing;

public sealed record EditSegment(Guid Id, string Path, double In, double Out, double Volume = 1, bool MuteVoice = false)
{
    public double Duration => Out-In;
    public void Validate()
    {
        if(string.IsNullOrWhiteSpace(Path)||Path.StartsWith(@"\\",StringComparison.Ordinal)||Path.StartsWith("//",StringComparison.Ordinal)
            ||!double.IsFinite(In)||!double.IsFinite(Out)||In<0||Out<=In||Duration>3600||!double.IsFinite(Volume)||Volume is <0 or >2)
            throw new ArgumentException("Segmento: requiere origen local válido, entrada/salida válidas y volumen de 0 a 2.");
    }
}
public sealed record EditProject(int Version, int Width, int Height, int Fps, EditSegment[] Segments,
    string? MusicPath = null, double MusicVolume = 0.5, bool Crop = false, double CropX = 0.5, double CropY = 0.5)
{
    public static EditProject Empty => new(1,1920,1080,60,[]);
    public double Duration => Segments.Sum(s=>s.Duration);
    public void Validate(bool requireMedia = false)
    {
        if(Version!=1)throw new ArgumentException("Versión de proyecto no soportada.");
        if(Width is <64 or >3840||Height is <64 or >3840||Width%2!=0||Height%2!=0||Fps is not(30 or 60 or 120)||Segments is null||Segments.Length>100)
            throw new ArgumentException("Dimensiones, FPS o número de segmentos inválidos.");
        if(!double.IsFinite(MusicVolume)||MusicVolume is <0 or >2||!double.IsFinite(CropX)||!double.IsFinite(CropY)||CropX is <0 or >1||CropY is <0 or >1)
            throw new ArgumentException("Mezcla o encuadre fuera de límites.");
        if(requireMedia&&Segments.Length==0)throw new ArgumentException("Añade al menos un clip al proyecto.");
        foreach(var segment in Segments){if(segment is null)throw new ArgumentException("Segmento vacío.");segment.Validate();}
        if(Segments.Select(s=>s.Id).Distinct().Count()!=Segments.Length||Duration>3600)throw new ArgumentException("IDs duplicados o proyecto mayor de una hora.");
    }
}

public sealed class EditHistory
{
    private readonly List<EditProject> undo=[];
    private readonly Stack<EditProject> redo=[];
    public EditProject Current {get;private set;} = EditProject.Empty;
    public bool CanUndo=>undo.Count>0;
    public bool CanRedo=>redo.Count>0;
    private static EditProject Snapshot(EditProject p)=>p with{Segments=p.Segments.ToArray()};
    public void Apply(EditProject project)
    {
        project.Validate();undo.Add(Snapshot(Current));if(undo.Count>100)undo.RemoveAt(0);redo.Clear();Current=Snapshot(project);
    }
    public void Undo(){if(!CanUndo)return;redo.Push(Snapshot(Current));Current=undo[^1];undo.RemoveAt(undo.Count-1);}
    public void Redo(){if(!CanRedo)return;undo.Add(Snapshot(Current));Current=redo.Pop();}
}
