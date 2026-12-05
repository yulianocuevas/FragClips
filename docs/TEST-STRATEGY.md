# Estrategia de pruebas

Estado: plan actualizado, 2026-12-04. Build C#/C++ sin advertencias con endurecimiento binario (`/GS /sdl /guard:cf /CETCOMPAT /DEPENDENTLOADFLAG:0x800`), checks headless automáticos en `Build.ps1` (`FragClips.Core.Checks` + `FragClips.Capture.Checks control/manifests` + `FragClips.App.Checks --headless`), codificación sintética, captura WGC con audio de proceso por NVIDIA/Intel, Instant Replay (incluyendo sesiones largas de 640 s con guardados de 5/10 min), biblioteca SQLite, editor con renderizado horizontal/vertical y pruebas reales de instalación/desinstalación MSI por usuario. Siguen pendientes: pruebas en juegos reales con anti-cheat/fullscreen exclusivo, hardware AMD físico, resistencia de 2–8 h con medición de deriva A/V y firma/distribución comercial. Evidencia en [ENCODING.md](evidence/2026-12-04/ENCODING.md), [CAPTURE.md](evidence/2026-12-04/CAPTURE.md), [REPLAY.md](evidence/2026-12-04/REPLAY.md) y [GAMES_AND_WORKSPACE.md](evidence/2026-12-04/GAMES_AND_WORKSPACE.md).

## Niveles

- Unitarias: intervalos, reloj/base de tiempo, estados, retención/refcounts, cuotas, colisiones de nombre, comandos de editor y validación de proyectos.
- Integración: journal/publicación/SQLite, IPC real y cancelación, migraciones, mux/remux, pistas y proyectos con medios conocidos.
- Hardware: WGC/DXGI, NVENC, WASAPI, preview GPU y recuperación. No sustituir por mocks.
- UI: teclado, lector de pantalla, DPI mixto, errores, bandeja y estado confirmado.
- Distribución: instalación limpia, actualización con datos, interrupción y desinstalación conservando medios.

## Ensayos prioritarios

| Ensayo | Método | Evidencia y éxito |
|---|---|---|
| T-01 Captura y encode | Patrón SDR con contador visual de frames y reloj; 1080p60, H.264 real | Registrar adaptadores, formato y tiempos; decodificación completa sin error |
| T-02 Sincronía | Generador audiovisual con destello y pulso conocidos al inicio, periódicamente y al final de 2 h | Medir desplazamiento entre señal visual/sonora en fuente y salida, descontando latencia del generador; desviación ≤50 ms |
| T-03 Replay | Guardar 30/60/180/300 s; antes del llenado y en límites de GOP; diez solicitudes superpuestas | Archivos decodificables, intervalos reales documentados, retención correcta y cola acotada; exceso rechazado claramente |
| T-04 Concurrencia | Replay + grabación manual + guardado; añadir exportación según política | No detener captura; registrar descartes por etapa y cola; export espera/cede recursos cuando corresponde |
| T-05 Resistencia | 2 h funcionales y 8 h con calentamiento inicial medido | Sin crash/deadlock; memoria, handles y referencias vuelven a presupuesto; no crecimiento sostenido sin explicación |
| T-06 Fallos | Terminar motor en cada paso de publicación; disco lleno mediante volumen de prueba; audio desconectado | Finalizados intactos; provisionales identificados; reconciliación idempotente y sin borrado de medios ajenos |
| T-07 Cambios de fuente | Cierre/minimización, resolución, monitor/DPI, bloqueo y suspensión | Estado y época correctos, recuperación o error visible; no ampliar captura |
| T-08 Editor/export | Tres clips con VFR/CFR y audio variado; cortes, mezcla, encuadre y undo/redo | Hash de originales sin cambios; export coincide en tiempos y composición; decode completo |
| T-09 Biblioteca | 10 000 metadatos sintéticos separados de producción; archivos ausentes/movidos | p95 ≤1 s en búsqueda/primera página, caché fría/caliente documentada; no referencias huérfanas ocultas |
| T-10 Distribución | Windows limpio y actualización con catálogo/proyectos existentes | Instalación y migración correctas; desinstalar conserva medios por defecto |

Los medios sintéticos son fixtures de prueba identificados, nunca datos ficticios presentados al usuario como producción. Pruebas de fallo solo sobre temporales/volúmenes controlados; no llenar el disco del usuario ni desconectar sus dispositivos sin coordinación.

## Medición

Para FPS/impacto del juego, usar escena o benchmark reproducible: sin FragClips, captura activa y guardado/exportación. Al menos tres ejecuciones comparables con alimentación, temperatura, driver y ajustes registrados; mostrar dispersión y frame times, no solo promedio. Definir presupuestos CPU/GPU/RAM tras medir el ensayo; no inventar métricas no disponibles.

Contadores separados: frames recibidos, slots previstos, duplicados, descartes por cola, enviados al encoder, paquetes generados y frames de salida. Registrar causas y duración de ventana. El objetivo <1 % se evalúa contra slots previstos atribuibles al pipeline en la carga estable definida; una fuente a menos FPS debe declararse por separado.

Latencia UI: desde orden recibida hasta acuse visible, al menos 100 acciones para p95. Tiempo de guardado: orden → archivo validado/publicado, medido aparte. Medir búsqueda con al menos 100 consultas representativas, excluyendo la creación inicial del dataset y declarando caché.

Sincronía: no basta escuchar el video. Usar patrón con correlación visual/sonora y explicar precisión, offset de la fuente y herramienta. Diferenciar desfase constante de deriva. B-frames y AAC no deben confundirse con timestamps corruptos.

## Registro de evidencia

Cuando existan pruebas, guardar metadatos en docs/evidence/<fecha>/<ensayo>/ con commit o hash del código, comandos, versiones, configuración, resultados, logs depurados y resumen. Clips reales y grandes quedan fuera de Git; registrar hash y ubicación local no sensible cuando haga falta. Distinguir Passed, Failed y NotRun con causa; no transformar NotRun en éxito.

La CI ejecuta pruebas puras y de archivos sintéticos donde proceda. Hardware, anticheat y rendimiento requieren un runner/equipo adecuado y resultados locales. No afirmar compatibilidad de juegos por superar una prueba de captura del escritorio.
