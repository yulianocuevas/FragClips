# Roadmap

Actualizado: 2026-12-05 (0.2.0-alpha). No se asignan fechas de entrega hasta validar el pipeline y conocer recursos disponibles.

## Incremento 0.2.0-alpha

El usuario autoriza completar los pendientes y comunica un clip real correcto; no proporciona todavía juego, resolución ni FPS de esa sesión. No se convierte ese reporte en certificación de todos los equipos. Acepta continuar sin firma por no disponer de certificado.

Implementados: grabación continua junto al replay (retención de segmentos cerrados con límite 32 GiB y reserva de finalización), atajo independiente personalizable, cierre ordenado del motor, recuperación explícita de búfer/grabaciones y MKV abierto, selección/reconexión al mismo endpoint de audio, indicador separado sin inyección, contraste del sistema y uso en ventanas pequeñas. Las pruebas UI quedan aisladas y sin bandeja. Trabajo privado configurable en otra unidad, sin mover clips anteriores.

Verificados con fuentes propias: grabación mayor al búfer con clip simultáneo y rotación, cierre nativo, interrupción real/recuperación, fragmento truncado, idempotencia y hashes originales. UI: grabación de 27 s con búfer de 15 s, atajo y clip simultáneo. QSV con audio de proceso propio 120 s: archivos válidos; jitter de un par de pulsos iniciales hasta 77 ms y final 11 ms, por lo que no se certifica estabilidad AV prolongada. NVENC 1440p60 produce archivos válidos, conservando repeticiones medidas. Core, headless, render y empaquetado se verifican por CI; instalación/desinstalación se añade al runner limpio.

Se conservan fuentes, recetas/parches y avisos del motor con hashes en una release auxiliar y en el instalador. La licencia propia no se decide por este incremento. No se declaran resueltos derechos comerciales de patentes/marcas ni aceptación P0 universal.

Pendientes externos o de validación: AMD físico y más equipos, juegos reales/fullscreen exclusivo/anti-cheat, batería de sesiones de 2 h/8 h y rendimiento comparativo. La revisión visual del indicador quedó limitada por un error de inicialización de la herramienta de UI (ruta de assets no encontrada, incluso después de reiniciarla). C: estuvo lleno durante el trabajo y posteriormente volvió a disponer de espacio; no se borraron archivos personales para resolverlo. La firma se aplaza por elección expresa del usuario. Continúan futuras capacidades avanzadas del editor; esto no transforma la alpha en versión comercial 1.0.
## Estado y aprobaciones

- 2026-12-05: el usuario pidió revisar los avances de 0.1.1 y autorizó corregir fallos y aplicar mejoras. 0.1.2 conserva el rediseño existente e incorpora recorte multiclips con tiempos cuantizados, recuperación mediante recibos persistentes, inicio dotnet correcto, reproducción por teclado, búsquedas sin resultados atrasados, hash obligatorio de actualizaciones y mantenimiento MSI con carpeta conservada. Instalación/actualización ensayadas con identidad aislada para mantener la instalación del usuario abierta.
- Organización solicitada: componentes instalados en Programs/FragClips; configuración, búfer, miniaturas, diagnósticos, previews y recibos en AppData/FragClips. El destino visible recibe clips terminados. Añadida organización de archivos técnicos antiguos con protección de sesiones recientes/en uso y conservación de rutas de medios. Evidencia de 0.1.2 en docs/evidence/2026-12-05/FIXES_0.1.2.md. La implementación posterior de bandeja, descubrimiento multitienda, audio ampliado y actualizador supera los pendientes históricos listados debajo; no acredita todavía hardware/juegos reales ni cierre comercial.
- Petición adicional: una carpeta de clips por juego, por ejemplo Call of Duty, con nombres de archivo legibles. Se aplica a detección automática y selección manual por ejecutable; se conserva la separación de datos internos y no se desplazan medios anteriores sin identificación fiable del juego.

- Solicitud del usuario: comenzar FragClips.
- Fase 0: revisión documental, inventario y propuesta completados; viabilidad práctica pendiente del ensayo.
- Fase 1 autorizada por el usuario el 2026-12-04: comenzar, descargar/colocar lo necesario y abarcar GPU del mercado, no solo la GPU de referencia.
- Cambio de alcance: NVIDIA, AMD e Intel entran desde P0; añadir fallback CPU explícito para hardware sin encoder viable. No prometer todos los codecs ni rendimiento universal por marca.
- Ejecutado: SDK .NET 10.0.404 local, FFmpeg LGPL compartido con hashes, Git local, solución Core/EngineHost/Checks y pruebas sintéticas H.264 en NVIDIA, Intel y CPU. AMD pendiente de equipo físico.
- Segundo incremento: helper C++/WinRT con WGC de ventana, audio WASAPI de proceso y opciones explícitas de sistema/micrófono. Fixture audiovisual de cinco segundos verificada con NVENC/QSV; CPU sin audio, ventana inválida y cancelación también verificados. Readback CPU temporal; no validación de juegos ni estabilidad larga. Ver docs/evidence/2026-12-04/CAPTURE.md.
- Continuar autónomamente dentro del alcance autorizado; consultar solo cambios relevantes de alcance, costes o decisiones irreversibles.
- El usuario reiteró expresamente que el resultado final debe ser una app funcional con interfaz gráfica y demás funciones, distribuida con instalador .msi o .exe. Los comandos/fixtures actuales son herramientas internas de validación y no sustituyen App/WPF, biblioteca, editor ni distribución.
- Tercer incremento: anillo de segmentos, reservas de intervalos, video MKV de GOP 2 s, audio WAV segmentado con memoria acotada y guardados MP4 concurrentes con captura. Cola limitada, cuota y estados persistidos por operación. Guardados se disparan por programación de ensayo; integración UI/atajos y recuperación automática siguen pendientes.
- Cuarto incremento: App WPF/MVVM con selección explícita de ventana, inicio/detención, guardado manual sin programación, estados y reproducción de clips de sesión. Validado mediante interfaz sobre fixture propia. Ejecutable de desarrollo publicado con runtime relativo; biblioteca/editor, atajos globales, instalador y perfiles prolongados siguen pendientes.
- Quinto incremento, autorizado por las reiteraciones de continuar: detección de juegos reconocidos al entrar en primer plano y perfiles propios; Alt+F10 inicial reasignable; preferencias locales, colisiones sin perder el atajo anterior, liberación al cerrar. Flujo propio probado por UI con guardados en segundo plano y sesión superior a 13 min. El usuario solicitó usar NVIDIA App como referencia de funcionamiento y una interfaz moderna/profesional; se organiza en Captura/Biblioteca/Editor, sin copiar marca ni introducir dependencia NVIDIA.
- Sexto incremento en integración: biblioteca SQLite con recuperación de clips propios, miniaturas, búsqueda/favoritos/nombres; proyectos versionados, autosave, recorte/división/orden/volumen, música y exportación nueva horizontal/vertical. Render sintético mixto/audio/silencio y conservación de originales verificados; revisión UI y MSI local en curso. No equivale a cubrir todos los EDT/EXP P0 ni a validación de juegos reales.
- Alpha local: biblioteca/editor integrados y revisados por UI; MSI x64 autocontenido con instalación/desinstalación real y hashes. Se añadieron lapsos hasta 600 s y perfiles nativo/1080p/1440p a 30/60 FPS. Ensayo propio de 640 s publicó 300/600 s mientras capturaba; el cierre reveló una carrera corregida y reproducida mediante retardo nativo de prueba. Ruta mejorada con conversión GPU NV12 y pipe privado directo (sin zero-copy); 1440p60 genera clips válidos pero conserva repetidos y no acredita 60 imágenes únicas/s. Release QSV con audio propio también verificado. Ver evidencia de juegos/espacio de trabajo.
- Siguen pendientes P0: grabación manual continua concurrente, bandeja/overlay y más acciones globales, dispositivos/reconexión de audio, recuperación de segmentos abiertos, pruebas de juegos reales y AMD físico, rendimiento/accesibilidad y cierre comercial/licencias/firma/actualización. La alpha instalable no se presenta como finalización de la especificación maestra.

## Entregas

| Fase | Entrega | Dependencias | Puerta de salida |
|---|---|---|---|
| 0 — Propuesta | Requisitos, arquitectura, tecnologías, entorno, pruebas y riesgos | Especificación e inventario | Documentos coherentes y decisión de aprobar/corregir perfil/stack |
| 1 — Viabilidad | Ensayo captura → GPU/encoder → audio → archivo; segmentos y guardado básico | SDK .NET, interop/headers y herramientas verificadas | Archivo decodificable, timestamps trazables y guardado 30/60 s sin detener captura; consumo medido y riesgos críticos revisados |
| 2 — Fundación | Proyectos mantenibles, contratos, IPC, configuración, logging y shell accesible | Resultados de fase 1 | Build reproducible, pruebas de estados/IPC y decisiones actualizadas; ningún control falso |
| 3 — Captura/replay | Duraciones P0, grabación concurrente, atajos, recuperación y bandeja | Fundación/pipeline | REP/REC/AUD/CAP aplicables verificados; resistencia y fallos de disco/dispositivo |
| 4 — Biblioteca | SQLite, importación, miniaturas, reproducción y detección básica | Publicación segura | LIB-001/002 y búsqueda con volumen de referencia; reconciliación y migraciones probadas |
| 5 — Edición/exportación | Timeline multiclips no destructivo, proyectos, audio y encuadre | Biblioteca y render validado | EDT/EXP P0, undo/redo y autosave; preview coincide con exportación completa |
| 6 — Candidato comercial | Instalación, actualización, accesibilidad, rendimiento y avisos | P0 integrado | Matriz real publicada, licencias resueltas, ninguna pérdida reproducible de medios confirmados ni fallo crítico abierto |
| 7 — Evolución | P1/P2 priorizados | Lanzamiento estable y demanda | Criterios propios, hardware y licencias antes de anunciar cada función |

Las pruebas de estabilidad y rendimiento comienzan con el primer pipeline; no se aplazan hasta la fase 6. La fundación reutiliza el ensayo tras refactorizarlo, sin tratarlo como producto comercial terminado.

## Backlog inmediato autorizado

1. SDK .NET local y build C#/C++ completados, sin advertencias.
2. Git local inicializado con exclusiones para herramientas, binarios, temporales y medios; sin remoto/publicación.
3. Diagnóstico por DXGI y codificación H.264 multivendor implementados. Captura WGC real de ventana conectada mediante helper nativo.
4. Readback por CPU implementado y medido; optimizar transferencias y arranque del encoder. No equiparar output CFR con frames únicos ni afirmar zero-copy.
5. NVENC/QSV verificados con captura audiovisual de fixture y CPU sin audio; AMF pendiente de equipo AMD. Selección por adaptador explícito aún pendiente.
6. Audio WASAPI de proceso y medición corta A/V implementados. Replay ahora usa audio segmentado y remux de clips; sistema/micrófono, reconexión y prueba A/V a 2 h siguen pendientes.
7. Entregar evidencia con comandos, límites y decisión técnica sobre consolidación.
8. Interfaz WPF básica conectada y verificada. Continuar con biblioteca SQLite, configuración/recuperación, editor y empaquetado .msi/.exe; no agregar botones simulados ni anunciar perfiles sin validar.

## Regla para desviaciones

Si falla la ruta GPU, no ocultar el problema usando CPU sin medirlo. Aislar captura, conversión, encoder y mux; comparar alternativa acotada, registrar resultado y revisar ADR. Si un requisito P0 resulta inviable, proponer cambio de alcance con evidencia antes de retirarlo.

## Publicación autorizada — 5 de diciembre de 2026

El usuario solicita subir la app a su repositorio para recibir actualizaciones. Autoriza publicar fuentes y la alpha en yulianocuevas/FragClips. CI comprueba cada subida y publica instalador/hash cuando cambia la versión; el actualizador existente comprueba al abrirse y ofrece instalación con confirmación. La firma y la licencia propia no se deciden por esta publicación.
