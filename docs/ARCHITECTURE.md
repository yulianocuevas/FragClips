# Arquitectura propuesta

Estado: fase 1 autorizada; arquitectura de producto en validación. Inventario DXGI, política de selección, codificación sintética y ensayo WGC/WASAPI de ventana implementados. Fecha: 2026-12-04. NVIDIA, AMD e Intel forman parte del alcance inicial.

## Decisión general

C#/.NET 10 LTS, WPF y MVVM para la aplicación Windows. Motor multimedia aislado en un proceso de usuario independiente, con D3D11, Windows Graphics Capture y WASAPI. La codificación se abstrae por capacidades: NVENC/NVIDIA, AMF/AMD, Quick Sync–VPL/Intel y CPU explícita. No acoplar el dominio ni replay a una marca. Adaptadores nativos pequeños solo donde la ruta GPU los requiera. FFmpeg local LGPL compartido elegido para el ensayo; mux/demux, decode y render de producto continúan sujetos a validación y revisión de distribución.

El aislamiento preserva UI y catálogo ante fallo nativo; no preserva por sí mismo la continuidad de captura. Un crash del motor interrumpe su época y exige recuperación. Alternativa de motor en proceso: menos IPC y preview más sencillo, pero un fallo nativo derriba toda la aplicación. La comparación se reabre si el coste del preview entre procesos resulta desproporcionado.

## Dependencias de código

```mermaid
flowchart TD
  App[App: WPF y MVVM] --> Core[Core: dominio y contratos]
  App --> Infrastructure[Infrastructure: SQLite, archivos y configuración]
  App --> Protocol[Protocol: mensajes IPC versionados]
  Host[EngineHost: coordinador multimedia] --> Core
  Host --> Protocol
  Host --> Media[Media.Windows: captura, audio y adaptadores]
  Media --> Native[Media.Native: D3D11 y adaptadores GPU si el ensayo lo exige]
  Infrastructure --> Core
```

Siete límites físicos máximos previstos para iniciar la discusión, no siete proyectos obligatorios del primer commit. El ensayo solo crea lo que utiliza. Core contiene tiempos, intervalos, estados y proyectos; no conoce WPF, IPC, COM, SQLite ni FFmpeg. Protocol limita contratos serializables y versiones; no transporta objetos de dominio arbitrarios ni punteros.

Módulos lógicos de detección de juegos, biblioteca, replay, editor y exportación se agrupan inicialmente sin crear una DLL por función. Separar cuando dependencia, pruebas o despliegue lo justifiquen.

## Flujo de datos en el motor

```mermaid
flowchart LR
  Source[Ventana o monitor seleccionado] --> WGC[Windows Graphics Capture]
  WGC --> GPU[D3D11: conversión y escala]
  GPU --> ENC[Encoder: NVENC, AMF, QSV o CPU explícita]
  WAS[WASAPI sistema y micrófono] --> Sync[Reloj, resampling y audio]
  ENC --> Seg[Segmentador con keyframes]
  Sync --> Seg
  Seg --> Ring[Búfer de segmentos en disco]
  Ring --> Save[Snapshot, retención y mux de clip]
  ENC --> Recording[Grabación manual: fan-out de paquetes]
  Sync --> Recording
  Save --> Publish[Publicación y registro de operaciones]
  Recording --> Publish
  Publish --> Catalog[Biblioteca: reconciliación e índice]
```

No enviar frames sin comprimir por JSON, named pipe ni stdout. Los buffers D3D11 permanecen en el motor; la vista previa utiliza una superficie compartida sincronizada o preview reducido, a validar. El preview nunca debe obligar a descargar todos los frames a CPU.

## Control, IPC y propiedad

Named pipes locales con acceso limitado al usuario actual; protocolo versionado, negociación, request ID, idempotencia de guardados, mensajes de error acotados y heartbeat. No abrir un servidor de red. El proceso de aplicación posee catálogo/configuración; el motor posee dispositivos, encoder y segmentos. Editor conserva modelos inmutables/operaciones; export worker trabaja sobre una instantánea de proyecto.

El coordinador inicia motor bajo el mismo usuario sin elevación. Cerrar ventana oculta UI si hay trabajo activo y preferencia de bandeja; salir envía cierre controlado, drena/publica lo posible y detiene el motor. Si la UI muere, el motor aplica un lease/timeout definido: no seguir capturando indefinidamente sin controlador ni indicador. Reinicio consulta registro de operaciones y anuncia pérdida de continuidad.

## Tiempo y sincronía

Reloj monotónico de sesión basado en QPC; convertir timestamps de cada fuente a enteros en una base común. No usar DateTime para PTS. UTC solo para metadatos; zona del usuario para mostrar fechas.

Video CFR 60 propuesto: planificador produce slots; duplicar o descartar conscientemente, con contadores separados. PTS de presentación y DTS de paquetes codificados se mantienen distintos si hay reordenamiento. Inicialmente evaluar B-frames desactivados para simplificar latencia y recuperación; decidir tras medir calidad/coste. No corregir DTS ordenándolo por PTS.

Audio interno float a 48 kHz propuesto, buffers acotados por fuente y resampling gradual frente a deriva. Insertar silencio explícito ante ausencias controladas; no comprimir el tiempo de la sesión. Reinicio de dispositivo, suspensión o formato incompatible inicia discontinuidad/época nueva. La granularidad de AAC debe contemplarse en el corte y padding.

## Búfer y guardado

Comparación de estrategias:

| Estrategia | Ventaja | Coste/riesgo | Decisión |
|---|---|---|---|
| Paquetes en RAM | Sin escrituras constantes, acceso rápido | Memoria proporcional al bitrate/duración; pérdida al caer el proceso | No para replay largo P0 |
| Segmentos en disco | Memoria acotada, inspección y recuperación | Escritura sostenida, cuota, keyframes y metadatos | Recomendado para P0 |
| Híbrido RAM/disco | Puede reducir latencia y modular I/O | Más estados, sincronización y recuperación | Posponer hasta mediciones |

Segmentos candidatos de unos 2 s, cerrados en keyframe con GOP controlado. MKV como candidato recuperable; comparar con fMP4 en el ensayo y validar compatibilidad real de streams y timestamps. Un segmento no se publica como completo hasta cerrarse. Si se necesitan frames del segmento abierto al guardar, sellarlo en el siguiente keyframe o crear un corte seguro sin bloquear al productor; medir y comunicar esa latencia.

Cada segmento registra sessionId, epochId, intervalo monotónico, streams, ruta temporal, estado y referencias. Snapshot del guardado fija Tsolicitud y [Tsolicitud−duración, Tsolicitud]; limita al historial existente. Retención protege segmentos; la eliminación solo actúa sobre completos, expirados y sin referencias. Cola propuesta: un mux activo y hasta tres solicitudes esperando; rechazo visible cuando se llena. No acumular solicitudes ilimitadas.

Corte rápido: incluir preroll decodificable y registrar tiempos efectivos; el final puede variar hasta un frame de video y un paquete de audio según implementación. El presupuesto de inicio será hasta un GOP, a medir. No añadir contenido posterior a Tsolicitud aunque se espere al cierre físico del segmento. Recorte exacto requiere render/transcodificación y queda como modo separado.

Grabación manual consume el mismo stream compatible mediante fan-out de paquetes y conserva su propio estado de cierre; no necesita retener toda la grabación en el anillo. Archivos largos pueden fragmentarse internamente o usar contenedor recuperable antes del remux final. La UI informa diferencia entre grabando y finalizando.

## Publicación y recuperación

1. Persistir intención con ID y destino no colisionante.
2. Escribir provisional en el volumen de destino; verificar cierre, streams y timestamps.
3. Renombrar a definitivo cuando el sistema de archivos lo permita.
4. Marcar publicación e incorporar al índice SQLite de forma idempotente.
5. Liberar referencias y limpiar temporales propios.

No existe transacción atómica entre un archivo y SQLite. Un journal de operaciones y reconciliación cubre cada frontera de interrupción. En destinos entre volúmenes usar copia provisional y validación en destino antes de publicar; no simular atomicidad global. No prometer persistencia frente a pérdida física o cachés de hardware.

## Estados y carga

Captura: Stopped → Starting → Running → Recovering → Running o Faulted; Stopping drena y libera. Replay: Off/Warming/Ready/Saving/Degraded. Saving es una operación concurrente, no detiene Ready. Grabación: Idle/Recording/Finalizing/Failed. Audio mantiene estados por fuente. UI muestra estado confirmado, no solo el comando enviado.

Callbacks hacen trabajo mínimo. Cola GPU acotada propuesta de 3 frames; overflow descarta con causa y contador, sin bloquear el juego. Audio tiene su propio presupuesto y discontinuidad explícita si se rebasa. Guardados publican fuera del hilo de captura. Exportación se pausa o espera si compite con captura/encoder; compartir una GPU no implica capacidad ilimitada.

## Editor, persistencia y límites

Proyecto JSON versionado con referencias a medios por ID, timeline racional, transformaciones, pistas y mezclas. Cambios mediante comandos para undo/redo; autosave a archivo separado con publicación segura. Validador rechaza tiempos negativos, rutas externas no consentidas y consumo excesivo. Preview y exportación comparten el modelo de composición, aunque usen resoluciones diferentes.

SQLite: migraciones, transacciones locales y reconciliación de archivos; thumbnails/ondas son caché. Consultas paginadas y tareas cancelables. Un decodificador/render worker separado es candidato para medios no confiables y exportación; su aislamiento no sustituye validar límites ni actualizar dependencias.

## Pendientes que debe resolver el ensayo

Interop WGC/D3D11, coste de preview, formatos aceptados por NVENC, sincronización WASAPI, build FFmpeg redistribuible, mux de dos pistas de audio y límites reales con juego activo. Las APIs oficiales son puntos de partida documentados, no evidencia de que esta arquitectura ya funcione [S01–S07, S11](SOURCES.md).

## Implementación inicial real

Core define adaptadores, proveedores y estados de evidencia; EngineHost enumera DXGI y ejecuta procesos con argumentos estructurados, timeout, cancelación y salida acotada. Los candidatos NVENC/AMF/QSV/OpenH264 se prueban sin capturar contenido. Quick Sync solicita implementación hardware D3D11 explícita para evitar confundir AUTO_ANY con soporte físico. GPU ausente, encoder no compilado, fallo y éxito se mantienen distintos.

El ensayo de encoder usa frames sintéticos en memoria CPU. El nuevo ensayo de captura usa texturas WGC, un slot pendiente y readback D3D11 en el worker, seguido de pipe BGRA acotado hacia FFmpeg. El callback no realiza readback ni I/O. Esto valida captura/codificación, no zero-copy. La selección de dispositivo es automática por backend, no por cada adaptador; vinculación explícita multi-GPU pendiente. El orden de selección actual no es un ranking de rendimiento entre fabricantes.

El helper nativo publica metadatos y espera un handshake de inicio antes de fijar origen QPC. Video sale CFR con contadores de duplicados, slots tardíos y tiempos de readback/escritura. Audio se captura en un worker a PCM16/48 kHz, con timestamps WASAPI convertidos a la misma base QPC, y se coloca en un buffer limitado por duración (máximo 30 s por ensayo); huecos se rellenan con silencio y se cuentan. Micrófono opcional va a pista independiente. Al terminar se crea WAV, se muxean pistas AAC/MP4 y se valida decode completo antes de publicar. No es aún el pipeline segmentado continuo del producto.

El controlador requiere fuente, audio y micrófono explícitos; fixture prohíbe micrófono y loopback global. Ctrl+C/cancelación termina solo los hijos propios y no publica parciales. Fallos generan failure-report.json. La arquitectura IPC persistente, preview de producto y recuperación entre épocas siguen pendientes; el búfer se implementa en el incremento siguiente descrito abajo.

## Incremento de replay

Core.Replay.SegmentRing implementa intervalos, reservas y expiración sin archivos ni APIs Windows. EngineHost.Replay coordina captura, segmentación, cuota, cola y publicación; el callback WGC sigue sin realizar guardados. El mismo encoder persiste durante toda la sesión y sus segmentos se consumen mediante manifest de cierre.

AudioRecorder.RecordSegments conserva como máximo tres bloques PCM de dos segundos por fuente, alineados a QPC y publicados como WAV completos. El video se divide en MKV de dos segundos con B-frames desactivados e IDR forzado en los backends hardware. El anillo incorpora video y sus pistas cuando todos están cerrados; protege también segmentos futuros de solicitudes pendientes.

Un worker remuxa video y codifica audio a AAC al guardar. Verifica keyframe, PTS/duración, streams y decode completo antes de publicar. Las reservas se liberan después del guardado o fallo. La limpieza solo elimina temporales de índices deterministas expirados y sin reserva; las rutas finales de clips están fuera del búfer.

Este incremento aún es un controlador diagnóstico de hasta 120 s con guardados programados. Las operaciones persisten estado, pero no hay reconciliación automática tras un crash. API de interfaz/atajos, preview y ejecución prolongada siguen pendientes. Véase [ADR-0002](decisions/0002-replay-segments.md).

## Primer escritorio

App WPF/MVVM reutiliza el coordinador de EngineHost y mantiene capturador/encoder nativos en procesos hijos. ReplayControl recibe órdenes manuales acotadas además de los disparos programados de ensayo; Progress comunica estados/clip publicado al dispatcher de UI. No hay dependencias del motor hacia WPF. La referencia al ensamblado EngineHost es una integración inicial; separar en biblioteca de aplicación/protocolo persistente cuando corresponda, sin duplicar reglas ni reescribir el dominio.

La vista ofrece solo funciones implementadas: captura de fuente elegida, replay, clips de sesión y reproducción. Biblioteca persistente/editor y preview de captura en vivo no se presentan como disponibles. Ver [DESKTOP.md](evidence/2026-12-04/DESKTOP.md).
