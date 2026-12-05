# Propuesta técnica y decisiones

Fecha: 2026-12-04. Estado: **fase 1 autorizada e iniciada**. El usuario autorizó las descargas necesarias y exigió soporte amplio de GPU: NVIDIA, AMD e Intel desde el inicio. SDK y FFmpeg locales descargados/verificados; codificación sintética inicial implementada. Las decisiones de producto siguen sujetas a resultados de viabilidad. Fuentes completas en [SOURCES.md](SOURCES.md).

## Comparación de interfaz

| Opción | Ajuste al producto | Coste/limitación | Recomendación |
|---|---|---|---|
| WPF + .NET 10 + MVVM | Windows, XAML, enlace de datos, ecosistema desktop; personalización propia | Preview D3D11/ventanas nativas debe validarse; no trae editor multimedia | Elegida como propuesta por concentrar esfuerzo en captura y edición |
| WinUI 3 | Framework recomendado por Microsoft para nuevas apps; controles modernos | Windows App SDK y despliegue adicionales; no resuelve por sí solo pipeline ni timeline | Alternativa sólida si el ensayo de preview/UI la favorece |
| Avalonia | Framework multiplataforma MIT | El motor sigue siendo Windows; validar hosting GPU y accesibilidad de la integración | Posponer mientras multiplataforma no sea requisito |

La elección de WPF es un juicio de ingeniería para este alcance, no una afirmación de que sea universalmente más rápido o superior. Referencias: [S01, S08, S09, S10](SOURCES.md).

## Decisiones propuestas

| ID | Decisión | Alternativas consideradas | Consecuencia y condición de revisión |
|---|---|---|---|
| TD-001 | C# y .NET 10 LTS x64, SDK fijado 10.0.404 | .NET STS, .NET 6 existente, C++ integral | SDK local instalado, firma Microsoft válida y ZIP contrastado con SHA512 oficial |
| TD-002 | WPF/MVVM | WinUI 3, Avalonia | Diseñar UI propia y validar preview; reconsiderar si interop limita la fluidez |
| TD-003 | WGC principal, DXGI para monitor explícitamente elegido | Solo duplicación, libobs | No hay backend universal; evitar fallback que amplíe contenido capturado |
| TD-004 | Motor separado en usuario estándar | Motor en proceso | IPC y preview más complejos, fallos nativos aislados; medir coste antes de consolidar |
| TD-005 | Ruta D3D11 desacoplada del proveedor; H.264 NVENC/AMF/QSV, CPU explícita | Encoder exclusivo NVIDIA, Media Foundation genérico | Backends de tres fabricantes desde P0; GPU desconocida/sin encoder conserva ruta CPU viable o explicación. Smoke tests CPU→encoder no acreditan ruta GPU final |
| TD-006 | Segmentos circulares en disco, GOP inicial 2 s | RAM o híbrido | Cuota y escrituras sostenidas; medir antes de prometer duraciones largas |
| TD-007 | WASAPI sistema/micrófono; por proceso cuando esté verificado | Loopback de dispositivo presentado como juego | Etiquetar alcance real; la captura por proceso tiene requisitos específicos de Windows |
| TD-008 | SQLite para metadatos; medios en disco | Base remota, incrustar videos en DB | Sin cuenta/nube, con reconciliación y migraciones |
| TD-009 | FFmpeg 8.1 branch, LGPL compartido, build n8.1.4-3-gdda796fddf-20261204 para ensayo | FFmpeg global GPL, Media Foundation, libobs | Archivo/ejecutables fijados por hash; licencia LGPLv3 del paquete y dependencias a auditar antes de distribución |
| TD-010 | Instalador tradicional por usuario como candidato inicial; actualización manual segura | MSIX y Store | Cerrar elección en fase de distribución tras ensayar APIs/identidad y requisitos de firma |

NVENC requiere consulta de capacidades y creación real de sesión; el binario puede listar un encoder que el dispositivo no soporta. El SDK permite integración DirectX y expone contratos para consultar capacidades [S05](SOURCES.md).

## Dependencias y licencias: inventario preliminar

| Componente | Estado/versión | Condición antes de incorporar o distribuir |
|---|---|---|
| .NET/WPF | SDK 10.0.404 local; runtime 10.0.15 | SDK/host verificados; distribución del producto y avisos aún pendientes |
| Windows SDK | Detectado Include 10.0.26100.0 | Comprobar herramientas/librerías requeridas y términos del SDK; detectar carpeta no prueba instalación completa |
| Video Codec SDK/NVENC | Guía 13.0 consultada; SDK no inventariado localmente | Verificar versión compatible con driver, licencia de headers/samples y componentes redistribuibles; no empaquetar DLL del driver arbitrariamente |
| FFmpeg | Local LGPLv3 compartido n8.1.4-3-gdda796fddf-20261204, sin enable-gpl/nonfree | Sustituye al global para ensayos; no distribuir aún. Revisar dependencias, fuentes, avisos y reproducibilidad antes de empaquetar |
| AMD AMF | Backend h264_amf presente en FFmpeg local | No requiere instalar el driver AMD en este equipo; validar en hardware AMD y revisar SDK si se usa integración directa |
| Intel Quick Sync/VPL | h264_qsv presente; ensayo hardware correcto en Intel UHD | Integración directa opcional; validar generaciones y vínculo explícito a adaptador antes de anunciar cobertura |
| OpenH264 CPU | libopenh264 presente; ensayo sintético correcto | Fallback optativo. Revisar licencia y condiciones concretas de redistribución; no asumir cobertura de patentes por usar una compilación propia |
| libobs | No seleccionado | Revisar licencia GPL y obligaciones del código/versión concreta antes de cualquier integración; no usar como atajo sin decisión de licencia |
| SQLite | Microsoft.Data.Sqlite 10.0.15 incorporado con lock; esquema 2 | Metadatos locales; wrapper y dependencias nativas con licencias/avisos independientes; no confundir motor en dominio público con toda la cadena |
| Wrappers COM/D3D, MVVM y test runner | Sin seleccionar | Justificar mantenimiento, compatibilidad, origen, versiones y licencia; evitar lista anticipada de paquetes |
| Iconos, tipografías y recursos | Sin seleccionar | Crear propios o registrar licencia y atribución por activo |
| Instalador y certificado | Sin seleccionar | Comparar licencia de herramienta, costes de firma y canal; no hay certificado confirmado |

Actualización alpha: MSI tradicional por usuario mediante Windows Installer/makecab del sistema, cab incrustado MSZIP y runtime WPF x64 privado 10.0.15. Se eligió para preparar y verificar el instalador local sin contratar herramienta de autor ni certificado. No implica distribución comercial aprobada. Los archivos se validan con manifest SHA256 y se ensayan instalación/desinstalación; no hay autoactualizador. La ruta multimedia ahora convierte a NV12 en D3D11 y usa pipe privado directo al encoder; conserva readback CPU y no se anuncia zero-copy. Ver evidencia actual de juegos/espacio de trabajo.

FFmpeg documenta LGPL como base y componentes opcionales GPL, con obligaciones que dependen de la compilación real [S07](SOURCES.md). No se ha realizado una revisión jurídica final ni se ha estimado un importe de patentes. No hay costes aprobados. Firmas, servicios o componentes comerciales requieren presupuesto real antes de contratarse.

## Propuesta concreta para la fase 1

1. Preparar SDK .NET 10 x64 en una carpeta de herramientas local al proyecto y fijar versión; reutilizar MSVC/SDK de Windows disponibles cuando sirvan.
2. Crear solo los proyectos necesarios del ensayo, sin editor ni pantallas simuladas.
3. Selección explícita de una fuente; WGC → textura D3D11 → backend H.264 adecuado → archivo reproducible; registrar uso de recursos y timestamps.
4. Incorporar loopback de sistema y micrófono con reloj común; después probar por proceso.
5. Comparar segmentos MKV/fMP4 y guardar 30/60 s mientras captura continúa.
6. Entregar comandos reproducibles, muestra local sintética/no privada, mediciones y decisión de continuar o corregir arquitectura.

## Autorización y progreso

El usuario autorizó el 2026-12-04 comenzar y descargar/colocar lo necesario, ampliando explícitamente la cobertura a las GPU del mercado. Esta instrucción habilita fase 1 y corrige el aplazamiento de AMD/Intel. No volver a solicitar aprobación de inicio. No hay autorización implícita para comprar certificados, contratar servicios o publicar.

Entorno y primer ensayo sintético terminados. Build sin advertencias y 12 checks de política correctos; 120 frames H.264 por NVIDIA, Intel hardware y CPU decodificados íntegramente. AMD figura como no presente y pendiente de prueba física. Captura/audio/replay y ruta GPU de producción continúan pendientes. Ver [evidencia](evidence/2026-12-04/ENCODING.md).

Actualización del segundo incremento: helper C++/WinRT WGC/WASAPI compilado y conectado a FFmpeg. Captura audiovisual propia verificada con NVENC/QSV; CPU sin audio, cancelación y HWND inválido también comprobados. Ya hay 21 checks de política. La ruta GPU optimizada y replay siguen pendientes. La elección temporal de readback CPU está documentada en [ADR-0001](decisions/0001-capture-spike.md); resultados en [CAPTURE.md](evidence/2026-12-04/CAPTURE.md).

Tercer incremento: replay segmentado implementado con reservas, retención, cola, cuota y publicación independiente. Se mantiene el readback CPU como limitación del ensayo; la captura no se reinicia para guardar. Memoria de audio acotada a tres bloques de dos segundos por fuente, en lugar de WAV de sesión completo. B-frames desactivados e IDR forzado por backend para cortes independientes. Ver [ADR-0002](decisions/0002-replay-segments.md) y [evidencia de replay](evidence/2026-12-04/REPLAY.md). Las CLI siguen siendo internas: interfaz funcional e instalador .msi/.exe forman parte obligatoria de la entrega posterior.
