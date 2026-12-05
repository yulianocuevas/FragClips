# Preparación y compilación

Estado: desarrollo local autorizado, no paquete comercial. Windows x64; PowerShell. No hace falta instalar drivers de todas las marcas: los backends consultan el hardware/driver real del equipo. No se ha cambiado ningún driver.

## Herramientas locales

Ejecutar desde la raíz:

```powershell
.\scripts\Setup.ps1
.\scripts\Build.ps1
.\scripts\Test-Encoding.ps1
.\scripts\Test-Encoding.ps1 -SmokeTest
.\scripts\Test-Capture.ps1
```

Setup descarga el SDK y FFmpeg definidos en tooling.lock.json de forma atómica (archivo `.tmp` validado antes de renombrar) cuando no están en la caché; compara SHA512/SHA256 antes de extraer y valida firma del host Microsoft y presencia de DLLs compartidas. No modifica PATH global ni necesita instaladores de GPU. Build utiliza el dotnet local, `NuGet.Config` del repositorio con `--locked-mode` y caché de paquetes en `.tools/nuget-packages/`. Las dependencias NuGet fijadas están en `src/FragClips.Infrastructure/packages.lock.json` (`Microsoft.Data.Sqlite 10.0.15` y sus paquetes transitivos `SQLitePCLRaw.*`).

**Prerrequisitos de máquina:** Windows 10/11 x64 (Windows SDK build ≥ 20348) y Visual Studio Build Tools con componente C++ x64 (`Microsoft.VisualStudio.Component.VC.Tools.x86.x64`).

**Checks automáticos y CI:** `scripts/Build.ps1` compila la solución + helper nativo endurecido (`/GS /sdl /guard:cf /CETCOMPAT /DEPENDENTLOADFLAG:0x800`, símbolos PDB archivados en `artifacts/symbols/`) y ejecuta automáticamente las comprobaciones headless (`FragClips.Core.Checks`, `FragClips.Capture.Checks control/manifests` y `FragClips.App.Checks --headless`). `scripts/Test-CI.ps1` añade además la prueba sintética de renderizado del editor (ver `.github/workflows/ci.yml`).

FFmpeg se descarga desde la release histórica autobuild-2026-12-04-12-45, con SHA-256 fijado. Sus ejecutables coinciden con los del paquete probado; ya no se depende del alias mutable latest.

Si NuGet no puede leer su configuración de usuario en un entorno restringido, la compilación puede requerir el permiso de ejecución correspondiente; no relajar permisos de carpetas ni cambiar configuración global. El primer intento en este entorno falló por ese acceso; el intento autorizado posterior pasó.

## Ejecutable inicial

Después de Build, EngineHost se encuentra en src/FragClips.EngineHost/bin/Debug/net10.0-windows/. Se puede ejecutar mediante el dotnet local:

```powershell
.\.tools\dotnet\dotnet.exe .\src\FragClips.EngineHost\bin\Debug\net10.0-windows\FragClips.EngineHost.dll adapters
```

El comando probe requiere ruta absoluta a ffmpeg.exe; el script Test-Encoding la resuelve desde el lock. Smoke-test exige una carpeta de evidencia nueva y no sobrescribe resultados existentes. Genera videos sintéticos, hace conteo de frames, decode completo y SHA256; guarda report.json con argumentos y resultados. Códigos: 0 correcto, 1 error de entrada/ejecución, 2 ensayo fallido o ningún encoder verificable, 130 cancelación.

Las comprobaciones Core son un ejecutable de pruebas sin dependencias externas, lanzado por Build; no hay test runner dotnet test. Build también compila la app WPF y el helper C++/WinRT mediante Build Tools, Windows SDK y cl, sin nuevos paquetes. El script obtiene el entorno MSVC solo para el proceso de compilación. Setup no inicia capturas.

## Ensayo de captura real

```powershell
.\scripts\Test-Capture.ps1 -Encoder auto -Seconds 5
.\scripts\Test-Capture.ps1 -Encoder qsv -Seconds 5
.\scripts\Test-Capture.ps1 -Encoder cpu -Seconds 3 -Fps 30 -Audio none
```

Sin WindowHandle se abre una fixture propia con pulsos visuales y, si se elige audio de proceso, sonido suave. No captura escritorio, audio de otras aplicaciones ni micrófono. Si una restricción de ejecución bloquea WGC, solicitar permiso para ese ensayo; no cambiar políticas de captura ni activar otro backend silenciosamente.

Para una ventana real, el usuario puede listar HWND con el comando windows y pasar -WindowHandle 0x... al script. No listar ni persistir títulos privados como parte de pruebas automáticas. Audio=process limita al proceso/árbol de la ventana, Audio=system incluye todo el endpoint de reproducción, y -Microphone activa explícitamente el dispositivo predeterminado de comunicaciones. No son equivalentes. Sistema/micrófono todavía no verificados con dispositivos reales; nunca probarlos implícitamente.

Duración máxima diagnóstica: 30 s. Video BGRA pasa por CPU/pipe y se codifica en paralelo; audio PCM va a WAV temporal y se muxean pistas al cerrar. Los archivos auxiliares permanecen en la carpeta de ensayo para inspección. Esto aún no implementa replay ni limpieza/reconciliación de producción.

capture-report.json registra metadatos, argumentos, contadores, hash y medición audiovisual; qualityWarnings separa validez del archivo de presupuesto de rendimiento. Un MP4 válido no acredita calidad comercial ni cumplimiento del perfil 1080p60. Ventana cerrada o redimensionada termina la época con error; no cambia al monitor. Ctrl+C cancela y no publica el parcial como clip.

Las comprobaciones optativas FragClips.Capture.Checks reciben tres rutas absolutas: ffmpeg.exe, helper nativo y carpeta nueva. Prueban HWND inexistente y cancelación de fixture propia sin audio/micrófono; no se ejecutan automáticamente durante Build.

## Ensayo de Instant Replay

```powershell
.\scripts\Test-Replay.ps1
.\scripts\Test-Replay.ps1 -Encoder qsv -Seconds 15
.\scripts\Test-Replay.ps1 -Encoder nvenc -Seconds 75 -BufferSeconds 60 -SaveAt '35:30,68:60' -Audio none
```

Sesión diagnóstica de 6–120 s, búfer de 2–60 s y cuota de 4–1024 MiB. SaveAt usa parejas instante:duración en segundos; todas las solicitudes se realizan durante la misma captura y encoder. Máximo 20 solicitudes y cuatro pendientes totales, con un worker y hasta tres esperando. Auto prueba hardware, CPU requiere elección explícita. El script solo ofrece fixture propia; la CLI permite HWND elegido con las mismas reglas de privacidad de captura.

El segmento abierto se espera hasta su cierre sin detener la captura. Puede haber una latencia de guardado de aproximadamente un GOP más drenaje de audio y validación. El inicio es rápido/alineado a keyframe y puede agregar preroll; no se anuncia recorte exacto. El final se cuantiza a frame anterior o igual a la solicitud y se verifican PTS. Si falta historial se informa LimitedHistory, sin generar material inexistente.

El resultado contiene clips/, buffer/, estados .operation.json, progreso y replay-report.json. Temporales retenidos y diagnósticos permanecen para inspección. Los clips ya publicados sobreviven a cancelación o cuota. La limpieza del anillo nunca borra clips finales. No hay reconciliación tras crash ni política definitiva de limpieza al desinstalar todavía.

El comando retorna 2 si algún guardado falló o fue rechazado, aunque otros clips estén publicados y válidos; 1 en error de sesión; 130 al cancelar. La cuota es supervisada por sondeo, no una barrera física de disco. Un helper viejo se rechaza por versión de protocolo; volver a compilar antes de probar.

FragClips.Capture.Checks también verifica límites de rutas, cuota sin llenar el volumen y cancelación de replay después de publicar un clip. Las pruebas no activan micrófono ni audio global.

## Paquete alpha local

```powershell
.\scripts\Build.ps1 -Configuration Release
.\scripts\Build-Package.ps1 -Clean
```

Genera WPF x64 autocontenido con runtime privado .NET 10.0.15, helper Release, binarios explícitos de FFmpeg (`ffmpeg.exe`, `ffprobe.exe` y DLLs compartidas, excluyendo `ffplay.exe`), avisos generados dinámicamente desde `packages.lock.json`/`tooling.lock.json` y manifest SHA256. Los símbolos PDB se archivan fuera del paquete en `artifacts/symbols/`. El instalador MSI incluye soporte de *Major Upgrades* (`Upgrade` + `FindRelatedProducts`/`RemoveExistingProducts`), versionado de binarios en tabla `File`, limpieza automática del directorio temporal y salida por defecto en `artifacts/installers/FragClips-0.1.0-alpha.msi`; `-OutputMsi` permite elegir otra ruta nueva. `-Clean` reconstruye desde cero sin residuos previos.

`scripts/Test-Installer.ps1 -Msi <ruta>` instala temporalmente en una carpeta nueva del proyecto, verifica hashes/registro/acceso y exige retirar todos los archivos del paquete al desinstalar, conservando medios ajenos dentro y fuera de esa carpeta. Rechaza intervenir si ya encuentra el producto o su acceso. Esta prueba modifica transitoriamente el registro de instalación y el menú Inicio; no ejecutarla sobre una instalación del usuario. No equivale a VM limpia ni prueba de upgrade.

La alpha entregada fue instalada/desinstalada en el equipo de ensayo. Al arrancar desde su layout usa `%LOCALAPPDATA%\FragClips` y `Vídeos\FragClips`, sin rutas a `.tools`; el módulo coreclr se verificó dentro de la carpeta autocontenida. No se instalan drivers ni herramientas globales. La primera apertura no captura. No hay firma ni publicación.

Checks adicionales: `FragClips.Capture.Checks shutdown` reproduce EOF del encoder seguido de teardown nativo demorado; `rejections` exige notificación de todos los rechazos de cola. Requieren rutas ffmpeg/helper/carpeta nueva y solo capturan fixture propia silenciosa. Usar los binarios de Release y no recompilar un helper mientras está activo.

## Restricciones de distribución

Actualización de escritorio: `scripts/Start-App.ps1` inicia la interfaz WPF y `scripts/Publish-Dev.ps1` produce artifacts/desktop/FragClips.App.exe, dependiente del runtime local relativo y del árbol del proyecto. Se verificó su apertura. No es un instalador ni una app portable; no reemplaza los checks de instalación limpia de la fase de distribución. No publicar ni empaquetar .tools/ sin revisión de licencias.

No distribuir .tools/ ni convertir la alpha local en una publicación comercial. FFmpeg local declara LGPLv3 y contiene dependencias adicionales; completar inventario/licencias/fuentes correspondientes/avisos y obligaciones de codec antes de redistribuir a terceros. OpenH264 es candidato CPU, sin asumir que una compilación de terceros tiene las condiciones de un binario distribuido por Cisco. La licencia propia, firma y actualización permanecen pendientes de decisión. El MSI local ya existe y despliega la app gráfica; no acredita esas decisiones comerciales.

## Publicación GitHub autorizada (5 de diciembre de 2026)

La autorización expresa del usuario permite publicar código y alpha en yulianocuevas/FragClips y sustituye las restricciones históricas de publicación local de este documento. El workflow CI publica una versión nueva de main únicamente después de compilar, comprobar y empaquetar. Se verifica el digest remoto del MSI antes de activar la release Latest. Para una publicación local ya probada: scripts/Publish-GitHubRelease.ps1 -SkipBuild -Target <commit> -NotesFile <archivo>. No se elige una licencia propia ni se firma el binario con esta operación. Véase THIRD_PARTY.md.

## Verificación 0.2 y temporales

Common/Build-Native colocan TEMP y TMP en .tools/temp del proyecto, solo para el proceso actual. Esto permite compilar en D: cuando C: está lleno; no cambia variables globales ni borra archivos personales. Build-Package copia avisos consolidados, inventario y referencia de fuentes desde third-party/. No empaquetar sus archivos de caché ni fuentes en el MSI.

CI compila con acciones oficiales fijadas por SHA y comprueba instalación/desinstalación del MSI en el runner limpio antes de publicar. No reemplaza la validación de una actualización en el equipo del usuario ni los ensayos largos/hardware real. Las pruebas gráficas usan App.Checks ui con rutas aisladas y AppPaths.IsDiagnostic: no crean icono de bandeja ni cambian el inicio de Windows. Nunca cerrar ni sobrescribir la app instalada del usuario para revisar una copia.
