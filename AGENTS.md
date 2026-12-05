# Instrucciones de trabajo — FragClips

## Estado y alcance

- 0.2.0-alpha (2026-12-05): usuario autoriza completar pendientes y confirma un clip real correcto sin indicar juego/resolución/FPS. Acepta expresamente alpha sin firma por no tener certificado. Grabación continua mediante archivo de segmentos cerrados/hardlinks sin otro encoder; replay concurrente; cierre ordenado mediante evento privado nativo (protocolo 5). Recuperación explícita conserva originales y marca idempotencia; fragmento abierto recuperado se nombra sin audio. No volver a eliminar buffers por antigüedad al iniciar. Copias UI usan AppPaths.IsDiagnostic, sin bandeja ni cambios de inicio Windows. Ver docs/releases/0.2.0-alpha.md y evidencia local PROGRESS_0.2.md.
- Empaquetado nuevo aislado en artifacts/package-0.2/app, MSI artifacts/installers/FragClips-0.2.0-alpha.msi. El disco C: quedó lleno durante el trabajo; compilación usa TEMP/TMP del proyecto en D: y no se borraron datos personales. No cerrar la instalación abierta del usuario. Validar instalación en runner limpio; no intentar instalar localmente sin espacio.
- Avisos consolidados third-party/licenses/DEPENDENCY-NOTICES.txt; fuentes del motor en release third-party-20261204 (no Latest), hash en third-party/sources.lock.json. No publicar artifacts ni configuración/medios. La versión de app se publica solo tras CI en main y versión nueva; fuentes auxiliares no deben sustituir Latest.

- Incremento 0.1.2-alpha (2026-12-05): conservar el rediseño y las vistas separadas de 0.1.1. Clips por juego mediante GameClipFolders: nombre del catálogo/perfil o ejecutable manual, no título de ventana. El destino visible no recibe session-* ni diagnósticos; datos en AppData/FragClips. Recibos en publications sobreviven a limpieza de sesiones; organizador de temporales antiguos conserva rutas de clips y omite sesiones recientes/en uso. Exportación usa trabajo interno; MediaPublisher verifica el volumen antes del rename y usa copia oculta para destinos en otro disco. NativeMetadata reintenta bloqueos acotados. Ver docs/evidence/2026-12-05/FIXES_0.1.2.md.
- Paquete de esta revisión: artifacts/package-0.1.2/app y artifacts/installers/FragClips-0.1.2-alpha.msi. Build-Package acepta -PackageDirectory y usa salidas de compilación aisladas. No sobrescribir ni cerrar una app del usuario para generar el paquete. Test-Installer admite PreviousMsi; New-Msi/Test-Installer admiten TestIdentity de 32 hex para aislar GUIDs, componentes, registro y accesos de pruebas. La instalación del usuario puede permanecer abierta durante esas pruebas. Los MSI intermedios se conservan en artifacts/installers/history; no son la entrega actual.

- Leer README.md y docs/ROADMAP.md antes de continuar. Alpha WPF: detección/perfiles, atajo global, biblioteca SQLite, editor y MSI autocontenido local ensayado con instalación/desinstalación, retiro de todos sus archivos y conservación de medios. Replay usa conversión GPU NV12 + readback CPU + pipe privado directo al encoder (protocolo 4); no es zero-copy. Fixture UI: 120 s; ventana real: hasta 24 h experimental; búfer máximo 600 s. Guardados reales de 300/600 s verificados; su ensayo largo reveló una carrera de cierre corregida y cubierta por regresión corta. No declarar P0/comercial completo.
- El usuario autorizó comenzar y descargar/colocar las herramientas necesarias, corrigiendo el alcance a NVIDIA, AMD e Intel desde el inicio. No volver a pedir aprobación de fase 1. Ver docs/ROADMAP.md.
- La especificación de producto está en FRAGCLIPS_MASTER_PROMPT_REVISADO.txt; la corrección explícita posterior del usuario sobre cobertura de GPU prevalece sobre aplazamientos de AMD/Intel.
- Documentar aprobaciones y cambios de alcance en docs/ROADMAP.md. No inventar aprobaciones ni resultados.
- Trabajar en español; identificadores y nombres de código en inglés.

## Cambios

- Revisar contenido y cambios existentes antes de editar. No borrar ni sustituir trabajo ajeno.
- No instalar herramientas globales, cambiar drivers ni configuraciones del sistema como efecto secundario. Preferir herramientas locales y versiones fijadas cuando su preparación esté autorizada.
- No generar proyectos vacíos por cada módulo lógico ni introducir dependencias sin justificar origen, versión, necesidad y licencia.
- No crear LICENSE vinculante, publicar, subir cambios o firmar versiones sin autorización aplicable.

## Ingeniería

- Separar UI, dominio y pipeline multimedia. Captura no depende de la UI; Core no depende de Windows, SQLite ni FFmpeg.
- No inyectar código ni hooks en juegos. No pasar de ventana a monitor o de un micrófono a otro silenciosamente.
- Colas y almacenamiento acotados, cancelación explícita y liberación determinista de recursos nativos/GPU.
- No bloquear el hilo UI ni realizar I/O bloqueante en callbacks de captura/audio.
- Reloj monotónico para medios; UTC para persistencia de fechas; zona local para presentación.
- Proteger segmentos referenciados por guardados; los originales del editor son inmutables.
- No borrar clips guardados para liberar temporales sin política explícitamente autorizada.
- FFmpeg se invoca con argumentos estructurados. No usar el binario global como dependencia oculta de producción.

## Validación

- Pruebas según riesgo y criterios de docs/TEST-STRATEGY.md. Una compilación o lista de encoders no acredita captura ni NVENC funcional.
- Registrar comando, entorno, resultado y límites de las pruebas. No declarar soporte por modelo de GPU solamente.
- Mantener docs/COMPATIBILITY.md y requisitos al cambiar capacidades. Registrar decisiones en docs/TECHNOLOGY-DECISIONS.md o ADR cuando corresponda.
- Ejecutar scripts/Setup.ps1 para verificar herramientas locales; scripts/Build.ps1 compila y ejecuta las comprobaciones de política; scripts/Test-Encoding.ps1 -SmokeTest prueba codificación sintética sin captura de contenido. No usar dotnet test como sustituto: el proyecto actual de checks es un ejecutable sin test runner externo.
- Build.ps1 también compila el helper C++ con MSVC y Windows SDK existentes. Test-Capture.ps1 abre una ventana propia y captura únicamente esa ventana y audio de ese proceso por defecto. Nunca ejecutar pruebas automáticas con --audio system o micrófono del usuario. Las pruebas de cancelación de FragClips.Capture.Checks son optativas y solo usan fixture propia sin audio.
- Test-Replay.ps1 ejecuta guardados reales programados en una ventana propia, con audio exclusivo de ese proceso o ninguno. Búfer/reservas están en Core; el almacenamiento y los procesos en EngineHost. Nunca eliminar un segmento reservado, ni usar la limpieza del anillo sobre clips publicados. Mantener límites diagnósticos de sesión y cuota explícitos.
- La entrega final exigida por el usuario es una app funcional con interfaz gráfica e instalador .msi o .exe. No presentar las CLI ni un instalador que solo las envuelva como entrega final.
- App usa MVVM y progreso confirmado. Primera apertura no captura; la detección automática se activa expresamente y se conserva si el usuario la habilita. Solo inicia sobre juegos reconocidos en primer plano y conserva esa fuente al cambiar de app. No hay detección universal, hooks ni garantía de fullscreen exclusivo/anti-cheat. Alt+F10 inicial, personalizable con RegisterHotKey y gestión de colisiones. Ver docs/evidence/2026-12-04/GAMES_AND_WORKSPACE.md.
- Start-App.ps1 abre src/FragClips.App/bin/Debug con runtime local: cerrar esa app antes de recompilar Debug. Publish-Dev.ps1 prepara artifacts/desktop/FragClips.App.exe con runtime relativo al proyecto; cerrar la copia publicada antes de sobrescribirla. El MSI se genera por Build-Package.ps1 con runtime autocontenido y layout propio; comprobar el resultado real antes de anunciarlo.
- FragClips.App.Checks prueba SQLite, preferencias, proyectos y registro/colisión/liberación de atajos (RegisterHotKey requiere sesión de escritorio fuera del sandbox). Su modo render usa medios sintéticos y exportación real horizontal/vertical, conservando hashes de los originales. No sustituye validación de juegos reales, editor completo ni instalación limpia.
- No recompilar el helper nativo ni binarios usados por una captura activa. Usar configuración/carpeta separada para comprobaciones independientes. Build-Package.ps1 publica Release autocontenido y copia el helper de Release: ejecutar Build.ps1 -Configuration Release antes. Test-Replay.ps1 admite -Configuration Release; no mezclar evidencias de helpers distintos. New-Msi.ps1 usa Windows Installer/makecab locales; Test-Installer.ps1 instala temporalmente en una carpeta del proyecto y desinstala, rechazando tocar un producto/acceso ya existente.
- No registrar contenido multimedia, credenciales ni identificadores sensibles en logs. Diagnósticos y clips permanecen locales salvo autorización.
