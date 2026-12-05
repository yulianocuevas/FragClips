# Entorno y compatibilidad

Estado actual 0.2.0-alpha: grabación/replay concurrentes, recuperación real, audio seleccionable con reconexión fijada, indicador no inyectado y contraste implementados. Los apartados antiguos que dicen que esas funciones no existen son históricos. Pruebas de 0.2: NVENC 1440p60 de 15 s (900 de salida,573 recibidos,340 repetidos,8 tardíos) y QSV/audio propio 120 s, con jitter registrado hasta 77 ms inicialmente y11ms al final. No se certifican60 imágenes únicas/s, AV de horas ni juegos/AMD no ensayados. El usuario comunica un clip real correcto sin especificar configuración. Firma aplazada expresamente. Nueva instalación/desinstalación se comprueba en CI limpio; la instalación del usuario permanece abierta durante desarrollo.


Actualización alpha 0.1.0: WPF/SQLite/editor/MSI y replay NV12/pipe privado integrados. Las secciones de ensayos anteriores debajo son evidencia histórica, no resumen de las funciones actuales.

- NVENC Release: fixture WGC de 2560×1440, 60 FPS de salida, 20 s, dos clips válidos. 1200 cuadros escritos, 890 recibidos, 361 repetidos y 14 tardíos; no certifica 60 imágenes únicas/s ni carga conjunta de juego real.
- QSV Release: fixture 960×540/30, 15 s con audio propio, cuatro clips publicados; 450 cuadros, dos repetidos, cero tardíos. La prueba A/V es corta.
- Búfer de 600 s: sesión propia 640 s sin audio, clips solicitados de 300/600 s publicados con captura activa, hashes conservados y anillo de 300 segmentos al terminar. Un falso error por orden de cierre se corrigió y se reprodujo con teardown de prueba de 750 ms.
- MSI autocontenido: instalación/desinstalación por usuario, acceso Inicio y hashes comprobados en este equipo. Sin VM limpia, firma, upgrade ni distribución comercial.
- AMD físico, juegos reales/anti-cheat/fullscreen exclusivo y estabilidad larga de dispositivos siguen pendientes.

Inspección inicial: 2026-12-04, America/La_Paz. El inventario inicial fue de solo lectura. Después el usuario autorizó preparar herramientas e iniciar fase 1 con NVIDIA, AMD e Intel. No se capturó contenido personal. La tabla de entorno conserva el inventario previo; las actualizaciones posteriores aparecen abajo.

## Entorno observado

| Elemento | Evidencia local | Interpretación |
|---|---|---|
| .NET | `dotnet --info`: host/runtime 6.0.36 x64; Microsoft.NETCore.App, AspNetCore.App y WindowsDesktop.App; ningún SDK | No compila la propuesta .NET 10. No confundir runtime con SDK |
| Windows | Registro: ProductName Windows 10 Pro; DisplayVersion 26H2; CurrentBuild 26300; UBR 9974; EditionID Professional. Environment.OSVersion: 10.0.26300.0 | Valores inconsistentes para identificar producto comercial; mantener build observada y verificar canal/versión real antes de prometer soporte |
| Windows SDK | Carpeta Include 10.0.26100.0 | Presencia de headers, no validación de todas las herramientas ni build de ejemplo |
| Build Tools | vswhere: Visual Studio Build Tools 2026, 18.7.11911.148, instancia completa | MSBuild encontrado fuera de PATH; compilación no ejecutada |
| C++ | vswhere localizó cl.exe MSVC 14.51.36231 Hostx64/x64 | Compilador encontrado fuera de PATH; entorno de desarrollo debe inicializarse para compilar |
| GPU | nvidia-smi: NVIDIA RTX A5500 Laptop GPU, driver 621.47, memoria total reportada 15360 MiB | Identidad/driver verificados; no acredita sesión NVENC ni rendimiento |
| FFmpeg | 8.1.1-full_build-www.gyan.dev; flags GPL/version3/static; lista h264_nvenc, hevc_nvenc, av1_nvenc y AAC | Encoders compilados en binario; no demuestra soporte de GPU para cada uno |
| Herramientas | git, ffmpeg y rg localizados en PATH; cmake, cl y msbuild no encontrados allí | No encontrado en PATH no significa no instalado; MSVC/MSBuild sí se localizaron con vswhere |
| Disco | D: ~3543 GiB libres; C: ~26 GiB al consultar | Instantánea orientativa, no benchmark de I/O ni reserva garantizada |

La consulta CIM del sistema operativo no tuvo acceso disponible. No se escaló ni se alteraron permisos. El inventario alternativo del registro y del kernel sí se obtuvo. No se consultaron números de serie, credenciales ni medios personales.

## Estados de evidencia

- No investigado: sin evidencia suficiente.
- Documentado por proveedor: capacidad declarada, pendiente de ensayo local.
- Verificado localmente: prueba ejecutada con configuración y resultado registrados.
- Parcialmente compatible: limitaciones observadas en prueba concreta.
- Incompatible: limitación documentada o fallo reproducible; indicar cuál.

## Matriz inicial anterior al ensayo

| Escenario | Estado | Evidencia/límite |
|---|---|---|
| RTX A5500 Laptop, H.264/HEVC NVENC | Documentado por proveedor | Matriz NVIDIA [S04](SOURCES.md); sesión real pendiente |
| RTX A5500 Laptop, AV1 por NVENC | Incompatible según proveedor | Columna AV1 encoding: NO en [S04](SOURCES.md); no confundir con decodificación |
| SDR 1080p60 con audio | No investigado localmente | Perfil de ensayo propuesto, aún sin archivo generado |
| 1440p120, 4K, replay >5 min | No investigado | No anunciar rendimiento |
| WGC ventana/monitor | Documentado por proveedor | [S02](SOURCES.md); integración FragClips pendiente |
| DXGI duplicación de monitor | Documentado por proveedor | [S03](SOURCES.md); fallback solo tras selección explícita |
| Audio de sistema y micrófono | No investigado localmente | Pipeline WASAPI pendiente |
| Audio por proceso | Documentado por proveedor | Ejemplo Microsoft requiere build 20348 o posterior [S06](SOURCES.md); no implica soporte de toda edición Windows 10 |
| Juegos DX11/DX12/Vulkan/OpenGL | No investigado | Seleccionar juegos/escenas reales y registrar API/modo/driver |
| Pantalla completa exclusiva, anticheat | No investigado | Sin certificación ni promesa universal; no inyección |
| Híbrido iGPU/dGPU y monitor externo | No investigado | Enumeración de adaptadores y pruebas de copia/preview pendientes |
| HDR extremo a extremo | No investigado; fuera de P0 | Requiere cadena completa, no solo soporte del encoder |
| Instalación/actualización/desinstalación | No investigado | No existe instalador |

## Matriz a ampliar

Por cada prueba registrar: build y canal del SO, versión de aplicación, GPU/adaptador fuente y encoder, driver, backend, juego/escena, API gráfica, modo ventana, monitor/DPI/resolución/Hz, codec/configuración, fuentes de audio, duración, almacenamiento y resultado. No colocar contenido privado en el repositorio.

Prioridad: equipo actual → Windows 11 estable soportado → iGPU/dGPU y monitor externo → otro NVIDIA con distinta generación → AMD/Intel cuando haya backend. Equipos no disponibles se declaran pendientes; no se sustituyen pruebas físicas por CI o declaraciones del proveedor.

## Actualización tras autorización y ensayo

- SDK .NET 10.0.404 local instalado; host/runtime 10.0.15; ZIP SHA512 contrastado con Microsoft y firma del host válida.
- FFmpeg local n8.1.4-3-gdda796fddf-20261204 LGPLv3 compartido, sin enable-gpl/nonfree; ZIP SHA256 contrastado con checksum de la release. No usa el FFmpeg global GPL.
- Git local inicializado, sin remoto. Solución con Core, EngineHost y comprobaciones ejecutables.
- DXGI detectó RTX A5500 Laptop, Intel UHD Graphics y Microsoft Basic Render Driver. Este último se reconoce como software y no habilita un backend hardware.

| Configuración sintética exacta | Estado | Resultado |
|---|---|---|
| H.264 NVENC, 1080p60, 120 frames, sin audio | Verificado localmente | Encode y decode completo correctos |
| H.264 Intel QSV, implementación hardware D3D11, mismo perfil | Verificado localmente | Encode y decode completo correctos |
| H.264 CPU OpenH264, mismo perfil | Verificado localmente | Encode y decode completo correctos; no acredita margen CPU con juego |
| H.264 AMD AMF | No investigado localmente | Encoder compilado, sin GPU AMD; no se ejecutó ni certificó |
| Captura real, audio, sincronía, replay y rendimiento sostenido | No investigado localmente | No incluidos en este primer ensayo |

AMD e Intel ya no se aplazan a versiones posteriores: son parte del alcance inicial. La prioridad siguiente incluye equipo AMD, Windows estable y escenarios híbridos. La falta de hardware de prueba no se resuelve instalando drivers de otra marca en este equipo. Evidencia: [ENCODING.md](evidence/2026-12-04/ENCODING.md).

## Segundo incremento: captura WGC y audio

| Configuración | Evidencia local | Límite |
|---|---|---|
| WGC ventana propia 960×540, output 60 FPS, NVENC + proceso WASAPI/AAC | 300 frames decodificados; cinco pulsos A/V, máximo desfase ~18.65 ms | 11 slots duplicados/8 tardíos observados; salida CFR no equivale a 60 frames únicos |
| Mismo ensayo con QSV hardware D3D11 | 300 frames; cinco pulsos, máximo ~23.83 ms | 66 duplicados/26 tardíos, arranque máximo del pipe ~378 ms; rendimiento por optimizar |
| WGC ventana propia 960×540, CPU 30 FPS, sin audio | 90 frames de tres segundos; pulsos visuales correctos | No prueba audio ni margen con juego |
| Ventana inexistente/cancelación | Rechazo sin fallback y sin publicación; cancelación sin helper huérfano | Pruebas sobre fixture propia |
| Audio de sistema y micrófono | Código implementado, no probado con dispositivos reales | No se accedió al audio privado ni al micrófono para pruebas |
| Juegos/anticheat, audio a 2 h, AMD y ruta zero-copy | Pendiente | No anunciar soporte verificado |

El entorno restringido bloqueó WGC con HRESULT 0x80070005; el ensayo autorizado fuera de esa restricción pasó. Esto no es un requisito de elevar la aplicación a administrador en producción: requiere usuario/sesión con permiso de captura. Los informes están en [CAPTURE.md](evidence/2026-12-04/CAPTURE.md).

## Tercer incremento: Instant Replay

- NVIDIA: sesión propia de 75 s, 30 FPS, sin audio, dos guardados solicitados de 30 y 60 s publicados durante la captura. El primero incluye un segundo adicional de preroll por alineación a GOP; no es corte exacto.
- Intel QSV: sesión de 15 s con audio de proceso segmentado; cuatro clips publicados, incluido historial parcial y solicitudes superpuestas. Medición corta audiovisual, no prueba de deriva a dos horas.
- CPU: cola sobrecargada con 20 solicitudes; cuatro publicados y 16 rechazados, sin cortar la sesión; no acredita captura con juego en un equipo sin encoder hardware.
- Cuota/rutas/cancelación: pruebas específicas sin llenar disco real ni borrar medios ajenos; el clip publicado se conserva al detener replay.
- AMD, sesiones de minutos/horas, GPU compartida con juego, atajos, interfaz y distribución aún pendientes.

Evidencia y límites: [REPLAY.md](evidence/2026-12-04/REPLAY.md).
