namespace FragClips.Core.Input;

// Values are the public Win32 MOD_* constants; Core does not call Windows APIs.
public sealed record Shortcut(uint Modifiers,uint Key)
{
    public static Shortcut SaveDefault => new(1,0x79); // Alt+F10
    public void Validate()
    {
        if(Modifiers>15 || Key is <0x08 or >0xFE || Key is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5)
            throw new ArgumentException("Selecciona una tecla válida, además de los modificadores opcionales.");
        if(Key==0x7B)throw new ArgumentException("F12 está reservada por Windows para depuración.");
        if(Modifiers==0 && !(Key is >=0x70 and <=0x7A))
            throw new ArgumentException("Usa Alt, Ctrl, Mayús o Win con esta tecla para evitar guardados al escribir.");
    }
}
