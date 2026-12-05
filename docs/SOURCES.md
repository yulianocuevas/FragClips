# Fuentes oficiales consultadas

Fecha de consulta: 2026-12-04. Son referencias para la propuesta, no pruebas de implementación. Las decisiones de versiones y distribución se revalidarán al incorporar dependencias. No se utilizó como fuente técnica ningún espejo de NVIDIA ni publicación de terceros aparecida en búsquedas.

| ID | Fuente | Hallazgo usado y límite |
|---|---|---|
| S01 | [.NET Support Policy](https://dotnet.microsoft.com/en-us/platform/support/policy) | .NET 10 figura como LTS activo. El SDK exacto se fijará al preparar herramientas |
| S02 | [Windows screen capture](https://learn.microsoft.com/en-us/windows/uwp/audio-video-camera/screen-capture) | WGC permite adquirir frames de ventana/display; validar interop desktop y capacidades en ejecución |
| S03 | [Desktop Duplication API](https://learn.microsoft.com/en-us/windows-hardware/drivers/display/desktop-duplication-api) | Alternativa basada en DXGI para duplicar escritorio; no equivale a selección privada de ventana |
| S04 | [NVIDIA Video Encode/Decode Support Matrix](https://developer.nvidia.com/video-encode-decode-support-matrix) | Fila RTX A5500 Laptop: Ampere, NVENC 7.ª generación, H.264/HEVC y no AV1 encoding; no acredita rendimiento en este equipo |
| S05 | [NVENC programming guide 13.0](https://docs.nvidia.com/video-technologies/video-codec-sdk/13.0/nvenc-video-encoder-api-prog-guide/index.html) | Integración de encoder, dispositivos DirectX y consulta de capacidades; comprobar SDK/driver/headers elegidos |
| S06 | [Application loopback audio sample](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/) | Captura por proceso/árbol, diferenciada del endpoint global; ejemplo exige build 20348 o posterior |
| S07 | [FFmpeg legal](https://ffmpeg.org/legal.html) | Licencia base LGPL y componentes opcionales GPL; configuración concreta determina obligaciones; revisión final pendiente |
| S08 | [WPF overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/overview/) | Framework Windows/XAML; no aporta por sí mismo motor de captura ni timeline |
| S09 | [WinUI 3](https://learn.microsoft.com/en-us/windows/apps/winui/winui3/) | Recomendación nativa de Microsoft para apps nuevas y distribución mediante Windows App SDK; WPF sigue siendo una alternativa evaluada para este alcance |
| S10 | [Avalonia desktop](https://avaloniaui.net/solutions/desktop) | Framework multiplataforma MIT; paquetes o productos adicionales pueden tener condiciones distintas |
| S11 | [FFmpeg formats](https://ffmpeg.org/ffmpeg-formats.html#segment_002c-stream_005fsegment_002c-ssegment) | Segmentación, contenedores y relación con keyframes; precisión real depende de stream y configuración |
| S12 | [SQLite copyright](https://sqlite.org/copyright.html) | Motor en dominio público; revisar wrapper y dependencias seleccionadas por separado |
| S13 | [Windows packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/) | Comparar MSIX, identidad de paquete y aplicaciones no empaquetadas antes de cerrar instalador |
| S14 | [OBS Studio COPYING](https://github.com/obsproject/obs-studio/blob/master/COPYING) | Referencia inicial de licencia GPL del proyecto; revisar versión/componentes si se reconsidera libobs |
| S15 | [Install .NET on Windows](https://learn.microsoft.com/en-us/dotnet/core/install/windows) | Revalidar soporte de sistema/edición para la versión de .NET seleccionada; evitar promesa general de Windows 10 |
| S16 | [AMD Advanced Media Framework](https://gpuopen.com/advanced-media-framework/) | API multimedia AMD para codificación/aceleración; soporte concreto depende de generación, driver y codec |
| S17 | [Intel Video Processing Library](https://www.intel.com/content/www/us/en/developer/tools/vpl/overview.html) | Acceso a capacidades de video Intel; verificar runtime y GPU concretos |
| S18 | [FFmpeg Windows builds y scripts](https://github.com/FFmpeg-Builds/FFmpeg-Builds) | Origen externo del paquete LGPL compartido del ensayo, contrastado con checksum de su release; no es un binario oficial compilado por el proyecto FFmpeg |
| S19 | [FFmpeg hardware device options](https://ffmpeg.org/ffmpeg.html#Advanced-Video-options) | QSV permite hw frente a auto_any; el ensayo solicita hardware y subdispositivo d3d11va explícitamente |
| S20 | [CreateDXGIFactory1](https://learn.microsoft.com/en-us/windows/win32/api/dxgi/nf-dxgi-createdxgifactory1) | Enumeración de adaptadores y liberación de interfaces COM |
| S21 | [Metadatos Microsoft .NET 10](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json) | URL y SHA512 del SDK 10.0.404 win-x64 usado en tooling.lock.json |
| S22 | [CreateForWindow](https://learn.microsoft.com/en-us/windows/win32/api/windows.graphics.capture.interop/nf-windows-graphics-capture-interop-igraphicscaptureiteminterop-createforwindow) | Creación de item WGC para un HWND seleccionado, sin captura implícita de monitor |
| S23 | [IAudioCaptureClient GetBuffer](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudiocaptureclient-getbuffer) | Timestamps QPC en unidades de 100 ns, flags de silencio/discontinuidad/error y contrato de liberar paquetes |
| S24 | [Ejemplo Microsoft de process loopback](https://github.com/microsoft/Windows-classic-samples/blob/main/Samples/ApplicationLoopback/cpp/LoopbackCapture.cpp) | Referencia de activación asíncrona y captura de proceso; implementación propia de FragClips sin copiar el ejemplo |

Para replay se reconsultó S11 (segment muxer y concat demuxer) el 2026-12-04. Las opciones de IDR se comprobaron también en el binario fijado con `ffmpeg -h encoder=h264_nvenc`, `h264_qsv`, `h264_amf` y `libopenh264`: NVENC expone forced-idr; QSV/AMF forced_idr. La consulta de opciones no acredita ejecución en hardware AMD; sus pruebas siguen pendientes.

Interfaz: [diálogos WPF](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/windows/how-to-open-common-system-dialog-box?view=netdesktop-8.0), OpenFolderDialog disponible desde .NET 8; [publicación .NET](https://learn.microsoft.com/en-us/dotnet/core/deploying/), búsqueda de runtime relativa con AppHostDotNetSearch/AppHostRelativeDotNet. Consultadas el 2026-12-04 para la implementación de la carpeta de destino y del ejecutable de desarrollo.

Inventario local obtenido con dotnet --info, registro CurrentVersion, Environment.OSVersion, vswhere, nvidia-smi, ffmpeg -version/-encoders y comprobación de rutas. El resultado local tiene prioridad para describir qué está instalado; la documentación tiene prioridad para describir contratos y soporte declarado, sin sustituir pruebas.
