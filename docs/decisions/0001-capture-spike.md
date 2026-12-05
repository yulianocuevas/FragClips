# ADR-0001 — Ensayo WGC/WASAPI antes de la ruta GPU optimizada

Fecha: 2026-12-04. Estado: adoptado para ensayo de fase 1; no arquitectura final del camino de frames.

## Contexto

La codificación sintética NVENC/QSV/CPU ya funciona, pero no prueba captura real ni sincronización. Hay MSVC y Windows SDK instalados. C++/WinRT permite usar directamente WGC y WASAPI sin añadir wrappers de terceros en este incremento.

## Decisión

Implementar un helper nativo acotado de 1–30 s. Captura solo el HWND solicitado, con indicador Windows activo; callback ligero, readback de textura en worker y salida BGRA mediante pipe acotado. EngineHost precomprueba el encoder real, inicia helper/FFmpeg, controla handshake, cancelación y validación. Audio de proceso, sistema y micrófono son modos explícitos; las pruebas automáticas solo usan fixture propia y audio de ese proceso o ninguno.

El audio temporal se alinea a QPC en un buffer limitado y se muxean sus pistas al finalizar. Una fixture visual/sonora permite comprobar contenido y offset, además de decodificar. Conservar contadores de repetición y latencia; no declarar el presupuesto de rendimiento aprobado por obtener 60 FPS CFR en el contenedor.

## Alternativas

- Interop C# mediante wrapper nuevo: menos lenguajes, pero requiere elegir y validar otra dependencia para WinRT/COM/D3D11.
- FFmpeg con captura GDI/monitor: menos integración, pero no valida WGC ni mantiene el alcance privado de una ventana de forma equivalente.
- Integración directa GPU/encoder desde el primer ensayo: objetivo final preferido, pero mezcla demasiados puntos de fallo antes de validar fuente, audio y reloj.

## Consecuencias y salida

Se copian frames a CPU y se bloquea solo el worker de salida ante backpressure, no el callback. Es un coste deliberado y medido, con degradación visible. Las pruebas ya muestran retrasos de arranque y repeticiones en hardware; no ampliar esta ruta a replay largo ni anunciar rendimiento final.

Antes de consolidar: comparar una ruta de texturas GPU y encoding continuo, corregir backpressure/timestamps si falla el presupuesto y sustituir buffer WAV diagnóstico por audio segmentado continuo. Validar cada backend en hardware real. No cambiar el modelo de dominio ni acoplarlo a NVIDIA para resolver la optimización.
