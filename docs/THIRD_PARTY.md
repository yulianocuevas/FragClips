# Componentes de terceros

El código propio de FragClips no recibe una licencia de código abierto por esta publicación. Las licencias de los componentes de terceros conservan sus condiciones.

El instalador incluye los avisos de .NET y la licencia LGPLv3 de FFmpeg en `licenses/`. FFmpeg se distribuye sin modificaciones con DLL separadas en `media/`; pueden reemplazarse por una compilación compatible conservando los nombres y la ABI. La app no instala controladores.

| Componente | Versión / procedencia | Licencia y fuentes |
|---|---|---|
| .NET / WPF | Runtime privado 10.0.15, SDK 10.0.404 | MIT y avisos de terceros incluidos; [dotnet/runtime](https://github.com/dotnet/runtime), [dotnet/wpf](https://github.com/dotnet/wpf) |
| Microsoft.Data.Sqlite / Core | 10.0.15 | MIT; [EF Core](https://github.com/dotnet/efcore) |
| SQLitePCLRaw | 2.1.13; versiones exactas en `packages.lock.json` | Apache-2.0; [SQLitePCL.raw](https://github.com/ericsink/SQLitePCL.raw). SQLite: dominio público, [fuentes](https://www.sqlite.org/download.html) |
| FFmpeg compartido | n8.1.4-3-gdda796fddf, build LGPL sin GPL/nonfree | LGPL-3.0-or-later; [fuente exacta dda796fddf41aaf3131fd154c56f367fed1d9cff](https://github.com/FFmpeg/FFmpeg/tree/dda796fddf41aaf3131fd154c56f367fed1d9cff), [archivo de fuentes](https://github.com/FFmpeg/FFmpeg/archive/dda796fddf41aaf3131fd154c56f367fed1d9cff.tar.gz) |

La compilación de FFmpeg procede de [FFmpeg-Builds, autobuild-2026-12-04-12-45](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-12-04-12-45). Sus [recetas y dependencias](https://github.com/FFmpeg-Builds/FFmpeg-Builds) y la salida de `media/ffmpeg.exe -buildconf` describen las opciones utilizadas. `tooling.lock.json` fija archivo, ejecutables y hashes; Setup rechaza archivos distintos. El inventario detallado de dependencias opcionales y las decisiones para una distribución comercial siguen pendientes; esta alpha no acredita ese cierre.

No hay relación ni afiliación con NVIDIA, AMD, Intel ni con los juegos detectados. Sus nombres identifican compatibilidad o perfiles.

## Fuentes y avisos distribuidos

La alpha incorpora los avisos de las dependencias en licenses/third-party y un inventario. Las [fuentes del motor](https://github.com/yulianocuevas/FragClips/releases/tag/third-party-20261204) se alojan junto al instalador en GitHub: FFmpeg, recetas y parches del proveedor, bibliotecas LGPL, LAME r7153, GLib y submódulos, y 352 fuentes Rust verificadas por Cargo.lock. Revisiones y SHA-256 en third-party/sources.lock.json e inventory.json. Los avisos de SQLitePCLRaw conservan la procedencia detallada en third-party/README.md. No se incluyen datos del usuario en esos archivos.
