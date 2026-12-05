# Requisitos y aceptación

Fecha: 2026-12-04. Estado: fase 1 autorizada; diagnóstico y codificación sintética inicial implementados. Fuente: especificación maestra revisada y corrección explícita del usuario a soporte NVIDIA/AMD/Intel desde P0. Los criterios completos siguientes aún no están verificados.

## Perfil de lanzamiento propuesto

Windows 11 x64 en versiones con soporte vigente y pruebas reales. Windows 10 requiere evaluación separada de edición, build y política de seguridad; no anunciar soporte general. Perfil inicial: SDR BT.709, 1920×1080, 60 FPS CFR, H.264 mediante NVENC, AMF o Quick Sync según capacidades verificadas; fallback CPU explícito con perfil reducido si es necesario. Formato 4:2:0 de 8 bits, audio interno a 48 kHz, estéreo de sistema y micrófono separado. Conversión y etiquetas de rango se fijan tras validar la cadena completa.

Replay inicial: 30 s, 60 s, 180 s y 300 s; personalizado hasta 300 s en P0. Duraciones mayores se habilitan después de pruebas específicas. Bitrate inicial de ensayo: 20 Mb/s de video, ajustable; es un parámetro de prueba, no una promesa de calidad. Un búfer de 300 s a ese bitrate ronda 750 MB decimales solo de video; sumar audio, segmentos retenidos y margen de VBR.

## Matriz P0

Los requisitos P0 están **aprobados como alcance de trabajo**, con aceptación final pendiente. La codificación sintética no cierra ENC-001 del pipeline completo. La dependencia indica qué debe existir antes de verificar el comportamiento; la evidencia se guarda según TEST-STRATEGY.md.

Avance de fase 1: CAP-001/ENC-001/AUD-001 tienen un ensayo integrado de ventana propia WGC con audio de proceso y NVENC/QSV; AUD-002 solo cuenta con medición de pulsos de cinco segundos, no aceptación a dos horas. El manejo de ventana inválida y cancelación está verificado; juegos, dispositivos, recuperación y perfil de rendimiento completo siguen pendientes. Ver [CAPTURE.md](evidence/2026-12-04/CAPTURE.md).

Avance de replay: REP-001/002/003 tienen implementación diagnóstica por segmentos y pruebas con fixture propia. Se solicitan 30/60 s mientras la captura sigue activa; el modo rápido conserva el keyframe inicial y puede añadir hasta un GOP de preroll. El ensayo limita sesiones a 120 s y búfer a 60 s: las duraciones de producto de 3/5 min, pruebas prolongadas, atajos e integración de interfaz todavía están pendientes. Esto no cierra la aceptación comercial P0 completa.

| ID | Requisito | Dependencias | Criterio verificable |
|---|---|---|---|
| CAP-001 | Seleccionar ventana o monitor compatible | Enumeración y backend | Mostrar fuente efectiva; capturar patrón conocido y detectar su cierre; nunca ampliar alcance sin consentimiento |
| CAP-002 | Recuperar el pipeline | CAP-001, estado de sesión | Resolver cambio de tamaño, suspensión y device lost con recuperación o parada explicada; medios finalizados intactos |
| ENC-001 | H.264 por hardware | CAP-001, consulta de capacidades | Abrir encoder real, generar archivo completo decodificable y registrar adaptador/configuración; fallo visible sin fallback oculto |
| ENC-002 | Backends NVIDIA, AMD e Intel desde P0 | DXGI, NVENC/AMF/QSV | Enumerar todos los adaptadores, verificar encoder en ejecución y probar cada fabricante en hardware disponible; ausentes quedan pendientes, no certificados |
| ENC-003 | Hardware diverso y fallback CPU explícito | ENC-002, presupuesto de recursos | GPU integrada/discreta, antigua o desconocida no provoca crash; ofrecer opciones viables, calidad/FPS reducidos y motivo; nunca asumir que toda GPU contiene encoder |
| AUD-001 | Sistema y micrófono opcional | Dispositivos, reloj común | Seleccionar, medir nivel, silenciar y capturar por separado; desconexión no cambia fuente silenciosamente |
| AUD-002 | Sincronía | AUD-001, ENC-001 | Desfase absoluto hasta 50 ms al inicio y final de sesión de 2 h, medido con patrón audiovisual |
| REP-001 | Búfer circular acotado | ENC-001, AUD-001, segmentos | Retener intervalo configurado dentro de presupuesto; sin crecimiento ilimitado; referencia activa impide borrado |
| REP-002 | Guardar pasado mientras captura continúa | REP-001, publicación segura | Guardados de 30/60/180/300 s repetidos y superpuestos sin detener captura; duración menor se informa si falta historial |
| REP-003 | Precisión de corte honesta | REP-002, timestamps | Modo rápido informa tolerancia de GOP y tiempos efectivos; ningún stream comienza con dependencias imposibles de decodificar |
| REC-001 | Grabación manual concurrente | Pipeline, fan-out | Iniciar/finalizar mientras replay funciona; compartir stream si configuración coincide; finalizar archivo verificable |
| UX-001 | Atajos globales y bandeja | Coordinador | Guardar, grabar, micrófono y abrir; rechazar duplicados internos y comunicar registro fallido; cierre UI conserva sesión según preferencia |
| CAP-003 | Detección básica de juegos | Procesos/ventanas | Añadir/excluir juego y seleccionar manualmente; varios procesos no producen cambios de fuente ocultos |
| LIB-001 | Índice SQLite y biblioteca | Archivos finalizados | Importar por referencia/copia explícita, buscar, filtrar, favorito, miniatura y reproducción; detectar ausentes sin borrar entradas silenciosamente |
| LIB-002 | Publicación y recuperación | Registro de operaciones | Reiniciar tras fallo entre archivo e índice sin duplicar ni perder el archivo confirmado; caché regenerable |
| EDT-001 | Edición no destructiva multiclips | LIB-001, decoder | Construir proyecto de tres clips, dividir, recortar, reordenar y ajustar dos pistas de audio; originales idénticos antes/después |
| EDT-002 | Proyecto y undo/redo | EDT-001, esquema | Guardar/abrir proyecto versionado, deshacer/rehacer cambios y recuperar autosave; localizar recursos movidos |
| EXP-001 | Exportar horizontal y vertical | EDT-001, ENC-001 | Exportar 1080p 16:9 y 1080×1920 9:16 H.264/AAC con encuadre manual; decodificar resultado completo y cotejar timeline/mezcla |
| EXP-002 | Control de trabajos | EXP-001, planificador | Cancelación limpia temporales propios; captura conserva prioridad; destino existente no se sobrescribe sin elección |
| SEC-001 | Privacidad local | Todos los módulos | Operación sin cuenta y sin subida de clips/audio; indicadores reales; sin cambio de ventana a monitor no autorizado |
| REL-001 | Instalación/actualización | Artefacto reproducible | Instalar en Windows limpio, actualizar con biblioteca existente y desinstalar conservando medios por defecto |
| NFR-001 | Resistencia y recursos | Pipeline integrado | 2 h funcionales y 8 h de resistencia sin crash/deadlock ni fuga sostenida; medir memoria y handles con causa de variaciones |
| NFR-002 | Fluidez y rendimiento | Métricas por etapa | Descartes atribuibles al pipeline <1 % en carga de referencia; acuse UI p95 ≤200 ms; no confundir captura con FPS del juego |
| NFR-003 | Biblioteca grande | LIB-001 | 10 000 metadatos: búsqueda/primera página p95 ≤1 s; declarar hardware y caché fría/caliente |
| UX-002 | Accesibilidad y DPI | Sistema de diseño | Recorrido de captura/biblioteca/editor con teclado, foco visible, lector de pantalla y DPI 100/150/200 % sin controles inaccesibles |

## Política de almacenamiento propuesta

Directorios separados para medios, temporales y caché. Reserva mínima inicial propuesta: mayor de 2 GiB o dos minutos del bitrate total configurado; ajustar mediante mediciones. No es una garantía frente a escrituras de otros procesos. Verificar espacio antes de empezar y durante la sesión; avisar y detener de forma controlada antes de agotarlo. Límites por volumen y margen para archivos en publicación. Un guardado pendiente retiene espacio adicional: la cuota debe contabilizarlo.

Cambios de resolución, codec o audio estructural crean una época nueva. P0 no remuxa épocas incompatibles como un único clip; guarda solo la época disponible e informa la limitación. Validar nombres Unicode, rutas largas y colisiones. Destinos de red o extraíbles quedan fuera del perfil inicial hasta probar su recuperación.

## Ampliaciones

P1: HEVC/AV1 donde proceda; duraciones hasta 30 min; pausa; capas extra; títulos; imágenes; transiciones; proxies; etiquetas/colecciones; perfiles avanzados. AMD/Intel ya son P0 por instrucción del usuario. P2: HDR integral, IA, multifuente, nube, subida y streaming. Los presets sociales aún no acreditan cumplimiento con plataformas.

## Trazabilidad y cambios

Cada implementación referenciará estos IDs y los ensayos correspondientes. Estados: propuesto → aprobado → en desarrollo → implementado sin verificar → verificado. Bloqueos y descartes llevan motivo. Modificar un umbral requiere registrar evidencia y decisión, no editarlo retroactivamente para aprobar una prueba fallida.
