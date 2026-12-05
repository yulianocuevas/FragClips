# ADR-0002 — Replay de segmentos con reservas y publicación independiente

Fecha: 2026-12-04. Adoptado para el ensayo de fase 1; límites diagnósticos explícitos.

## Contexto

El recorrido WGC → readback CPU → encoder ya produce archivos con audio, pero el WAV de sesión no permite guardar retrospectivamente antes de terminar ni mantiene memoria independiente de la duración.

## Decisión

- Codificar video una sola vez y segmentar MKV en GOP de dos segundos, sin B-frames. Solicitar IDR forzado por backend hardware; comprobar keyframe inicial y decode de cada clip publicado.
- Segmentar audio PCM de 48 kHz en bloques WAV cerrados de dos segundos, alineados al origen QPC. Mantener como máximo tres bloques en RAM por fuente y un margen de drenaje de 200 ms; contar huecos, errores de timestamp y muestras tardías.
- Tomar como cerrado un segmento de video solo cuando figura completo en el manifest del muxer. Incorporarlo al anillo cuando también estén cerradas sus pistas de audio requeridas.
- Reservar intervalos antes de encolar guardados. La reserva protege segmentos existentes y futuros que se solapen, incluso si expiran por antigüedad mientras el guardado espera.
- Ejecutar un guardado a la vez, con hasta tres solicitudes esperando. Rechazar el exceso explícitamente y liberar su reserva, sin detener la captura.
- Crear listas de concatenación de archivos propios y remuxar video a MP4 fuera del camino de captura. Codificar audio AAC al guardar, comprobar streams, duración, PTS, keyframe y decode completo, calcular hash y publicar mediante rename sin sobrescribir destinos.
- Persistir estados Requested/Waiting/Writing/Validated/Published o fallo/rechazo en archivos de operación. Son base para recuperación futura, no una afirmación de que exista reconciliación automática completa.

El inicio rápido se alinea al keyframe del primer segmento seleccionado y puede agregar hasta un GOP de preroll. El final se cuantiza hacia abajo a una frontera CFR del momento de la solicitud; comprobar que no haya PTS de video posteriores. Cuando el productor pierde slots por backpressure, repite la última imagen válida: no asigna una imagen recién capturada a un tiempo CFR ya pasado.

## Almacenamiento y fallos

Eliminar solo archivos deterministas de segmentos expirados y sin reserva en la carpeta temporal de la sesión. Los clips finales nunca participan de esta limpieza. Medir también segmentos abiertos y archivos de audio al aplicar cuota; ante exceso o menos de 2 GiB libres, detener la sesión e informar sin borrar medios del usuario. La cuota se vigila por sondeo y no es un límite físico del sistema de archivos sin margen de sobrepaso.

Los auxiliares y el anillo retenido al terminar permanecen en artifacts/ para inspección. No usar esta política diagnóstica como limpieza de producción ni presentar un parcial como un clip terminado.

## Límites y próximos pasos

Sesiones de 6–120 s; búfer 2–60 s; hasta 20 solicitudes programadas. El motor aún no recibe atajos ni acciones de una interfaz de usuario. El ensayo programado ejercita guardados reales mientras la captura está activa y conserva el mismo encoder durante la sesión.

Antes de consolidar: API de control/UI, sesiones prolongadas, reconciliación tras crash, actualización de épocas, rendimiento y transferencia GPU, pruebas AMD y dispositivos reales. No convertir estos programas internos en el instalador final: la entrega sigue siendo una app gráfica funcional con instalador .msi o .exe.
