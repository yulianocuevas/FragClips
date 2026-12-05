# Componentes y fuentes

Estos archivos conservan licencias de terceros; no conceden una licencia al código propio de FragClips.

- FFmpeg compartido, LGPLv3: fuente `dda796fddf41aaf3131fd154c56f367fed1d9cff`.
- Recetas de FFmpeg-Builds: `451e14d68f79cb7aa7916ff7f50961fc306ffb1f`, release `autobuild-2026-12-04-12-45`.
- Microsoft.Data.Sqlite 10.0.15: MIT, texto de EF Core v10.0.15.
- SQLitePCLRaw 2.1.13: sus paquetes declaran Apache-2.0. Los textos Apache/NOTICE se conservan del proyecto v2.1.12, última etiqueta pública de la rama 2.1 consultada; no se atribuye una etiqueta 2.1.13 inexistente.
- SQLite: dominio público; su aviso está incluido en el NOTICE de SQLitePCLRaw.
- .NET/WPF 10.0.15: licencias y avisos se copian del runtime utilizado al empaquetar.

Las fuentes del motor se distribuyen por separado de la app. El archivo de fuentes conserva archivos originales por revisión, recetas, configuración de FFmpeg, parches del proveedor, bibliotecas LGPL y dependencias Rust fijadas por Cargo.lock. No contiene clips, configuración ni datos del usuario. El inventario incluye también dependencias opcionales de las recetas; no debe interpretarse como una lista de funciones habilitadas de FragClips.

Los binarios FFmpeg del proveedor no fueron modificados. Sus DLL permanecen separadas y pueden sustituirse por una compilación compatible. FragClips no prohíbe la ingeniería inversa necesaria para depurar modificaciones de esos componentes. No se incluyen componentes FFmpeg habilitados con `--enable-gpl` o `--enable-nonfree`.

La publicación alpha no certifica patentes, marcas, derechos de contenido de juegos ni condiciones para una distribución comercial. El certificado de firma se aplaza por elección del usuario.
