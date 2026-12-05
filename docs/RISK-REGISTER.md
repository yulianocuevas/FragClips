# Registro de riesgos

Fecha: 2026-12-04. Probabilidad/impacto cualitativos iniciales; revisar tras fase 1. Responsable actual: desarrollo del proyecto, con decisiones de alcance/coste del propietario.

| ID | Riesgo | Prob./impacto | Mitigación y prueba de cierre | Estado/residual |
|---|---|---|---|---|
| R-01 | No hay SDK .NET | Confirmado inicialmente/alto | SDK 10.0.404 local fijado y solución compilada | Cerrado para este entorno; otras máquinas ejecutan Setup |
| R-02 | Interop WGC/D3D11/NVENC y copias GPU caras | Media/alto | Ensayo por etapa, registrar readbacks y coste; conservar superficies GPU | Abierto; arquitectura revisable |
| R-03 | Deriva de relojes audio/video | Media/alto | QPC, timestamps por fuente, resampling; T-02 a 2 h | Abierto; reconexiones crean discontinuidades |
| R-04 | Cortes no decodificables o temporales incompletos | Alta/alto | GOP/segmentos controlados, validación y T-03/T-06 | Abierto; precisión de remux limitada |
| R-05 | Borrado de segmento usado por un guardado | Media/crítico | Refcounts/snapshot, journal, concurrencia y fault injection | Abierto; ninguna limpieza de medios sin política |
| R-06 | Disco lleno o escritura sostenida elevada | Media/alto | Cuota, reserva, I/O acotado, parada controlada y pruebas en volumen de ensayo | Abierto; procesos externos pueden consumir espacio |
| R-07 | Captura accidental de escritorio/audio ajeno | Media/crítico | Selección y alcance visibles, fallback explícito, audio por proceso solo si real | Abierto; loopback de sistema capta otras apps por diseño |
| R-08 | Incompatibilidad con juego/anticheat/fullscreen | Media/alto | APIs externas sin inyección y matriz por juego/modo | Abierto; sin garantía universal |
| R-09 | Build multimedia y obligaciones de distribución | Alta/alto | FFmpeg local LGPLv3 compartido verificado; global GPL fuera del ensayo | Abierto para distribución; auditar dependencias/fuentes/avisos antes de empaquetar |
| R-10 | AV1 no disponible en GPU de referencia | Confirmado/medio | H.264 P0; consulta runtime; AV1 solo en equipos documentados y probados | Mitigación propuesta; AV1 local fuera de alcance |
| R-11 | Export compite con captura por GPU/encoder | Alta/alto | Planificador y límites; T-04 con juego real | Abierto; no asumir sesiones/rendimiento ilimitados |
| R-12 | Editor multipista expande alcance | Alta/alto | Una pista de video/dos audio P0, modelo no destructivo y prueba multiclips temprana | Abierto; capas/efectos P1 |
| R-13 | Datos del SO ambiguos y prueba en canal no representativo | Confirmado/medio | Conservar valores observados; validar en Windows estable soportado | Abierto; equipo estable adicional no confirmado |
| R-14 | Crash del motor aislado pierde replay en curso | Media/alto | Segmentos recuperables, lease, reinicio y estado visible | Abierto; aislamiento no equivale a continuidad |
| R-15 | Medio importado malicioso o desmesurado | Media/alto | Límites, argumentos estructurados, worker y dependencias actualizadas | Abierto; sandbox/worker no es garantía absoluta |
| R-16 | Instalación/firma/actualización no resueltas | Media/alto para lanzamiento | Elegir canal, ensayar migraciones y proceso de autenticidad | Abierto; certificado y presupuesto no confirmados |
| R-17 | Promesa de soporte para todas las GPU sin equipos de prueba | Alta/alto | NVENC/AMF/QSV desde P0, consulta real y fallback CPU optativo; matriz por generación | Abierto; NVIDIA/Intel sintético probado, AMD y otros modelos pendientes |

Ningún riesgo técnico se declara cerrado por haber escrito este plan. El cierre exige evidencia, fecha y revisión de la compatibilidad residual.

Actualización de fase 1: WGC/WASAPI y codificación real pasaron un ensayo propio de cinco segundos con NVENC/QSV; desfases de pulsos máximos entre ~13 y 24 ms según ejecución. R-02/R-03 siguen abiertos: hay readback CPU, slots tardíos de arranque y falta prueba a dos horas. El aislamiento/cancelación del helper pasó dos pruebas sin huérfanos, pero R-14 no se cierra hasta validar recuperación y segmentos. Ninguna prueba corta cierra compatibilidad universal ni rendimiento comercial.

Actualización de replay: R-04/R-05 tienen mitigaciones implementadas con GOP/IDR, reservas de intervalos y validación de clips; las pruebas cortas y de 75 s pasan, pero falta crash recovery automático y sesiones prolongadas. R-06 cuenta con cuota supervisada y prueba de parada sin borrar clips. La cola sobrecargada rechaza solicitudes explícitamente; no hay crecimiento ilimitado de trabajos. El modo rápido añade preroll y los slots tardíos se duplican con la imagen anterior, sin remapear frames futuros a tiempos pasados. Se mantienen abiertos los riesgos de producción y de compatibilidad.
