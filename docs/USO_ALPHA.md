# Usar FragClips Alpha

Esta alpha local permite probar captura/replay, biblioteca y edición. No completa todavía todos los requisitos P0 ni valida compatibilidad con cada juego/GPU.

## Instalar y abrir

El instalador de entrega es `artifacts/installers/FragClips-0.1.2-alpha.msi`. Muestra un asistente en español e instala por usuario en `%LOCALAPPDATA%\Programs\FragClips`, con accesos en Inicio y Escritorio. Incluye runtime y componentes multimedia. Conserva la carpeta elegida al actualizar mediante MSI. El actualizador de GitHub solo permite ejecutar descargas con SHA-256 válido; los paquetes locales siguen sin firma digital. Cierra la versión anterior antes de instalar la nueva.

La copia autocontenida de esta revisión está en `artifacts/package-0.1.2/app/FragClips.App.exe` y necesita conservar sus archivos. Es distinta del ejecutable de desarrollo de `artifacts/desktop`.

## Capturar un juego

1. En **Ajustes**, elige codificador, resolución, bitrate, FPS, destino y opciones de audio/experiencia. El perfil activo se resume en **Captura**. Automático prueba hardware disponible; CPU exige elección expresa. El audio del sistema y el micrófono requieren selección explícita. Las opciones 4K/120 FPS no certifican rendimiento con tu juego.
2. Configura **Historial del búfer**: desde 15 s hasta 10 min. La grabación circular comienza cuando inicia la captura; no existe historial anterior. Comprueba espacio libre: la cuota temporal aumenta con el historial y no elimina clips guardados.
3. En **Ajustes**, activa detección de juegos. Puedes explorar las tiendas/carpetas compatibles o añadir el `.exe` real del juego. Entra a su ventana; tras estabilizarse comienza el búfer. El descubrimiento es pasivo, sin hooks ni inyección.
4. Elige el lapso del clip y pulsa **Alt+F10** mientras juegas. Recibirás un sonido discreto y una notificación en la bandeja del sistema confirmando el guardado. La duración puede ser 5/10/15/30 s o 1/2/3/5/10 min. Al configurar un clip largo antes de capturar se amplía su historial.
5. Puedes cambiar el atajo pulsando el campo de combinación y **Aplicar atajo**. Si Windows lo rechaza, el anterior sigue activo si estaba registrado. Atajos dentro de la app: `Ctrl+1..4` (cambiar pestaña), `Ctrl+F` (buscar en biblioteca), `Espacio` (reproducir/pausar), `Ctrl+Z` / `Ctrl+Y` (deshacer/rehacer en el editor) y `Supr` (quitar segmento).

Al cambiar de aplicación sigue capturando la ventana del juego. Al cerrarse se detiene; no pasa al monitor. Si cambia de tamaño se intenta crear una época nueva de forma acotada; ese búfer comienza de nuevo. La detección habilitada se recuerda en próximas aperturas. **Detener captura** también desactiva la detección para impedir un reinicio inesperado.

Los clips se publican después de cerrar segmentos y validar el archivo; puede tardar varios segundos. El inicio rápido se alinea al keyframe y puede añadir hasta un GOP de preroll. Historial insuficiente se informa. **Repetidos/tardíos** permite observar degradación; un archivo a 60 FPS no garantiza 60 imágenes distintas por segundo. La fuente propia de prueba tiene un máximo de 2 min en la UI; las ventanas reales usan un límite de seguridad de 24 h aún no validado a esa duración.

## Biblioteca y editor

**Biblioteca** indexa medios locales y genera miniaturas; no copia ni renombra los originales. Importa hasta 200 archivos por lote. Busca por nombre, marca favoritos o cambia el nombre visible. La vista muestra hasta 1000 resultados. Quitar del índice conserva el archivo. Los medios movidos/eliminados se señalan como ausentes. Al arrancar se reconcilian MP4 publicados en nuestras carpetas de sesión, no todos los videos del equipo.

Selecciona un clip y **Añadir al editor**. La secuencia es una lista ordenada: cambia entrada/salida en segundos del original y aplica el recorte; puedes dividir, mover antes/después, quitar, deshacer o rehacer. Añade música y ajusta volumen. La música corta se repite hasta cubrir el proyecto.

Elige formato horizontal/vertical y FPS; **Generar vista previa** renderiza la secuencia con su encuadre y mezcla. Después de editar vuelve a generarla. **Exportar MP4** crea un archivo nuevo y valida video/audio completos; no sobrescribe un archivo existente. Puedes cancelar. El procesamiento de captura y la exportación no se inician simultáneamente en esta alpha.

Guarda proyectos `.fragclips` para continuar después. Referencian medios originales: conserva sus rutas. El autoguardado se ofrece mediante **Restaurar sesión** al volver a abrir; no reemplaza silenciosamente el proyecto actual.

## Datos y límites

Los clips terminados se organizan por juego dentro del destino elegido: por ejemplo, `Vídeos\FragClips\Call of Duty\Call_of_Duty_2026-12-05_…mp4`. Se utiliza el nombre del catálogo o de tu perfil; al seleccionar una ventana manualmente se reconoce su ejecutable. La ventana propia de prueba usa `Pruebas de FragClips`. La configuración, SQLite, miniaturas, búfer, diagnósticos, previews y recibos se guardan en `%LOCALAPPDATA%\FragClips`. Los ejecutables y DLL permanecen en la carpeta de instalación.

En **Ajustes → Captura → Almacenamiento local**, usa **Organizar carpetas antiguas** para archivar los archivos técnicos de sesiones anteriores. Conserva la carpeta `clips`, las rutas y el contenido de tus videos. Omite sesiones recientes (menos de cinco minutos), archivos en uso y carpetas no reconocidas. **Abrir datos internos** muestra la ubicación de funcionamiento.

Durante una publicación entre discos puede existir una copia oculta temporal en el disco de destino para terminar con un cambio de nombre atómico; se retira al terminar o cancelar. Los archivos finales no se muestran antes de completar esa copia. Los proyectos `.fragclips` se guardan donde elijas expresamente. Desinstalar conserva tus medios, configuración y biblioteca.

Pendientes: pruebas con juegos reales/anti-cheat/fullscreen exclusivo y AMD físico, rendimiento real a 4K/120 FPS, dos horas de sincronía, grabación manual continua concurrente, overlay, selección/reconexión completa de dispositivos de audio, recuperación de segmentos abiertos, HDR, preview GPU sin render temporal y firma/distribución comercial.

## Glosario rápido

- **Búfer circular (Instant Replay):** grabación continua temporal que borra lo más antiguo automáticamente para guardar solo los últimos segundos o minutos cuando pulsas tu atajo.
- **Fotograma clave (*keyframe*) y bloque (*GOP*):** punto de inicio completo del video cada 2 segundos; al guardar un clip rápido, el inicio se ajusta a ese punto y puede incluir hasta 2 segundos extra al principio (*preroll*).
- **Reconciliación al arranque:** comprobación automática al abrir FragClips que añade a tu biblioteca los clips confirmados de sesiones anteriores y limpia archivos temporales incompletos si la app se cerró de golpe.

## Grabación continua y recuperación (0.2)

Inicia el búfer sobre la fuente elegida y pulsa Grabar sesión, o Alt+F9 si Windows aceptó ese atajo. Puedes cambiarlo en Atajos y sistema. Se mantiene el guardado de clips con su atajo independiente. El inicio del archivo espera al siguiente keyframe, hasta aproximadamente 2 s; finalizar espera el segmento necesario y produce un MP4 en la carpeta del juego. El trabajo se limita a 32 GiB y conserva reserva para cerrar el archivo. No se anuncia capacidad ilimitada.

Ajustes permite seleccionar salida/micrófono. El predeterminado se fija al iniciar la sesión; si desconecta se reintenta el mismo dispositivo y se indica silencio temporal. No se pasa a otro micrófono. No se verificaron desconexiones físicas de todos los modelos en esta entrega.

Activa Mostrar indicador sobre el juego si quieres el estado en una ventana aparte. No roba el foco ni inyecta código. Pantalla completa exclusiva puede ocultarlo. Alt+Tab oculta el indicador si el juego deja de estar en primer plano; se conserva la fuente seleccionada.

Después de un fallo, Ajustes ofrece recuperar elementos reconocidos y no bloqueados. Conserva los segmentos originales y valida los MP4 antes de indexar. Un fragmento abierto se recupera como vídeo sin audio y se identifica en su nombre. Si el archivo es ilegible se informa el fallo; no se publica material corrupto como guardado correcto.

En Almacenamiento local puedes elegir otra unidad para búfer y grabaciones temporales. Se crea FragClips-Cache; no modifica el destino de clips ni mueve sesiones anteriores. Recupera elementos pendientes antes de cambiar esta ubicación. Liberar espacio nunca borra clips guardados automáticamente. Si la unidad del sistema está llena, libera espacio antes de instalar o actualizar: Windows Installer y la configuración necesitan escribir en ella.

Esta alpha no tiene firma de código, por elección del usuario. Los avisos y el enlace a las fuentes de FFmpeg se abren desde Ajustes. La instalación desde actualizaciones requiere confirmación.
