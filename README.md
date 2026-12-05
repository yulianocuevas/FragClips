# FragClips

Aplicación local para Windows de captura de videojuegos, Instant Replay, biblioteca y edición no destructiva.

**Entrega final comprometida como alcance:** aplicación con interfaz gráfica funcional y un instalador Windows `.msi` o `.exe`. Las herramientas de consola de esta fase son internas; no son el producto final.

**Estado al 5 de diciembre de 2026 — 0.2.0-alpha:** interfaz WPF con identidad propia, grabación continua junto al replay, recuperación de capturas interrumpidas, audio seleccionable, indicador sobre ventanas, contraste de Windows, bandeja, perfiles, atajos, biblioteca, editor y actualizaciones verificadas con SHA-256. Correcciones de recorte multiclips, recuperación de publicaciones, inicio con Windows y lectura de metadatos. Los archivos de funcionamiento se gestionan en AppData; el destino recibe clips terminados en una carpeta por juego, como `Call of Duty`. Búfer hasta 10 min; se ofrecen hasta 4K/120 FPS según configuración y la heurística de hardware actual, sin acreditar ese rendimiento con juegos reales. No es una versión comercial ni cumple todavía toda la especificación P0.

Descarga el instalador en [GitHub Releases](https://github.com/yulianocuevas/FragClips/releases/latest). Consulta [uso de la alpha](docs/USO_ALPHA.md) y [novedades de 0.2.0](docs/releases/0.2.0-alpha.md). No requiere SDK .NET ni el árbol del proyecto una vez instalado.

## Prerrequisitos del entorno de desarrollo

- **Sistema operativo:** Windows 10/11 x64 (build ≥ 20348 para *process audio loopback* de WASAPI).
- **Compilador C++ nativo:** Visual Studio Build Tools con carga de trabajo C++ x64 (`Microsoft.VisualStudio.Component.VC.Tools.x86.x64`) y Windows SDK.
- **SDK .NET y FFmpeg:** gestionados localmente en `.tools/` mediante `.\scripts\Setup.ps1` (no instala herramientas globales ni modifica `PATH`).

## Abrir la aplicación gráfica

Desde PowerShell en la carpeta del proyecto:

```powershell
.\scripts\Setup.ps1
.\scripts\Build.ps1
.\scripts\Start-App.ps1
```

`Start-App.ps1` abre directamente `src/FragClips.App/bin/Debug` usando el runtime local. Para el ejecutable de desarrollo `artifacts/desktop/FragClips.App.exe`, usa `.\scripts\Publish-Dev.ps1`. Para el MSI autocontenido, compila Release y ejecuta `.\scripts\Build-Package.ps1`. `-PackageDirectory <carpeta nueva>` prepara una salida independiente sin sobrescribir un paquete abierto; la compilación de publicación también usa salidas aisladas.

En la primera apertura no captura. En «Juegos y atajo» puedes activar detección e inicio automático del búfer: se recuerda tu elección, se espera un juego reconocido en primer plano y se detiene cuando cierra su ventana. Puedes añadir el ejecutable exacto de otros juegos. No se consideran juego las ventanas grandes por sí solas ni los launchers. No hay reconocimiento universal ni certificación de anti-cheat/fullscreen exclusivo.

Alt+F10 guarda el intervalo seleccionado aunque otra ventana tenga el foco; puedes reasignarlo y la app informa si Windows rechaza la combinación. No hay hooks ni inyección. El guardado puede agregar hasta un GOP de preroll; no existe historial anterior al inicio del búfer.

La ventana propia de prueba conserva un máximo diagnóstico de 2 min en la UI. Las ventanas reales, elegidas o detectadas, admiten hasta 24 h como límite de seguridad experimental. Se observó una sesión propia superior a 13 min, sin acreditar 24 h. Se guardaron y validaron clips de 5/10 min durante una captura propia de 640 s; el primero incluye un segundo de preroll. La ruta actual convierte BGRA a NV12 en GPU y lo transfiere al encoder por pipe privado; conserva readback CPU y no se anuncia zero-copy.

La biblioteca persiste en SQLite: importación local sin copiar originales, búsqueda, favoritos, nombre, miniaturas y recuperación de MP4 de nuestras sesiones. Vista limitada a 1000 resultados. El editor permite ordenar, recortar, dividir, deshacer/rehacer, mezclar música, guardar/restaurar proyectos y exportar MP4 nuevo tras validación completa. La vista previa se renderiza con el mismo pipeline. Ver evidencia actual (informe local); primer escritorio (informe local) es evidencia histórica.

**Objetivo de compatibilidad:** NVIDIA, AMD e Intel desde el alcance inicial, más fallback CPU explícito cuando sea viable. La RTX A5500 es un equipo de prueba; no una restricción del producto. No todas las tarjetas disponen de encoder ni admiten todos los codecs.

## Empezar por aquí

- [Propuesta técnica y decisiones pendientes](docs/TECHNOLOGY-DECISIONS.md).
- [Requisitos y aceptación](docs/REQUIREMENTS.md).
- [Arquitectura y diagramas](docs/ARCHITECTURE.md).
- [Plan por fases](docs/ROADMAP.md).
- [Entorno real y compatibilidad](docs/COMPATIBILITY.md).
- [Pruebas y evidencia](docs/TEST-STRATEGY.md).
- [Riesgos](docs/RISK-REGISTER.md).
- [Fuentes oficiales consultadas](docs/SOURCES.md).

La visión completa está en [la especificación maestra revisada](FRAGCLIPS_MASTER_PROMPT_REVISADO.txt). Estos documentos concretan su fase inicial; no sustituyen sus objetivos futuros ni aprueban automáticamente su implementación.

## Ejecutar el primer incremento

Desde PowerShell en la carpeta del proyecto:

```powershell
.\scripts\Setup.ps1
.\scripts\Build.ps1
.\scripts\Test-Encoding.ps1
.\scripts\Test-Encoding.ps1 -SmokeTest
.\scripts\Test-Capture.ps1
.\scripts\Test-Replay.ps1
```

El diagnóstico enumera adaptadores y candidatos; `-SmokeTest` genera 120 frames sintéticos de 1080p60 por backend disponible, verifica H.264 y decodifica el archivo completo. No captura pantalla, juego, micrófono ni audio del sistema. Los resultados quedan en `artifacts/`, fuera de Git. Estas CLI siguen disponibles como pruebas internas junto a la nueva interfaz.

`Test-Capture.ps1` abre una ventana de prueba propia, puede emitir pulsos suaves de sonido y graba solo esa ventana y su proceso durante cinco segundos; no captura el escritorio ni el micrófono. Produce clip.mp4 y capture-report.json tras verificar streams, decode y pulsos. Es una ruta de readback por CPU para validación, con límites de 30 s y sin Instant Replay. Ver resultados de captura (informe local).

`Test-Replay.ps1` prueba el motor de Instant Replay en una sesión propia de 15 s: búfer de 6 s, cuatro guardados, video y audio segmentados, clips MP4 validados y reporte en artifacts/. Incluye un guardado antes de llenar el historial y dos solicitudes próximas entre sí. No captura escritorio ni micrófono. Sus disparos programados aún no son atajos ni controles de usuario. Ver [diseño del búfer](docs/decisions/0002-replay-segments.md).

Consulta [preparación y compilación](docs/BUILD_AND_RELEASE.md) y resultados reales (informe local).

## Siguiente incremento

Ampliar pruebas de rendimiento con juegos reales, hardware AMD y sesiones de horas. 0.2 incorpora grabación manual concurrente, selección/reconexión del mismo endpoint de audio, recuperación de segmentos interrumpidos y fragmentos abiertos, indicador sin inyección y contraste de Windows. Se mantiene como alpha: no certifica anti-cheat, fullscreen exclusivo, rendimiento universal ni sincronía prolongada. La firma se aplaza por elección del usuario. Quedan funciones avanzadas de edición y validación de aceptación P0.

SDK .NET 10.0.404 y FFmpeg LGPL compartido preparados en `.tools/`, fijados en `tooling.lock.json`. No dependen del runtime .NET 6 ni del FFmpeg global. El código y el canal de actualización están en [yulianocuevas/FragClips](https://github.com/yulianocuevas/FragClips).

## Licencia y distribución

El usuario autorizó publicar el proyecto y la alpha en GitHub. No se ha elegido una licencia para el código propio. Consulta [componentes de terceros](docs/THIRD_PARTY.md); la alpha no se presenta como una versión comercial. Herramientas, vídeos e informes de la máquina se conservan localmente.

## Publicar las próximas versiones

Incrementa Version, AssemblyVersion y FileVersion en Directory.Build.props, añade notas en docs/releases/<versión>.md y sube a main. GitHub Actions compila C#/C++, ejecuta comprobaciones y render sintético, genera el MSI y publica una nueva release con SHA-256 si esa versión aún no existe. Si una comprobación falla, no publica. No reemplaza instaladores ya publicados. Los cambios sin incremento de versión solo ejecutan CI.

La app comprueba el canal al abrirse si la opción está activada y ofrece descargar e instalar; Windows Installer requiere confirmación. También puede consultarse manualmente en Configuración. Las releases alpha se mantienen como Latest para conservar la compatibilidad con el actualizador existente.

La grabación continua funciona con el búfer activo y comienza en el siguiente fotograma clave (hasta aproximadamente 2 s de espera). Alt+F9 inicial, personalizable e independiente del atajo de clips. Conserva segmentos aunque roten fuera del replay, con límite de trabajo de 32 GiB y reserva para finalizar el MP4. Se puede ubicar el trabajo privado en otra unidad mediante Ajustes. La recuperación no borra fuentes; los fragmentos abiertos se guardan con nombre Fragmento_sin_audio. El indicador es una ventana aparte para juegos en ventana/sin bordes; pantalla completa exclusiva puede ocultarlo.

Las [fuentes y avisos del motor](https://github.com/yulianocuevas/FragClips/releases/tag/third-party-20261204) se distribuyen por separado. El instalador conserva sus textos y el acceso desde Ajustes.
