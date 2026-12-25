# Anaquel

Gestor personal de documentos para Windows en el que **tus ficheros siguen siendo ficheros normales** en tus carpetas. Añade
una forma rápida de recibirlos, buscarlos, archivarlos y trabajar con ellos. La interfaz está en español.

> **Proyecto terminado.** La versión 2.5.0 es la última y este repositorio queda archivado: no se atienden incidencias ni
> contribuciones. Lo sustituye [**Scrinium**](https://github.com/rfog/Scrinium), que parte de este código.

## Qué hace

- **Inbox y bases**: lo nuevo cae en una bandeja de entrada y se archiva en carpetas normales, con sugerencias según los documentos parecidos.
- **Búsqueda por contenido** con índices propios (Lucene.Net): PDF, Office, ePub, HTML, Markdown y texto.
- **PDF**: anotar, OCR, girar, extraer, unir y reordenar páginas.
- **Feeds** RSS y Atom, con artículo completo y conversión a PDF.
- **IA opcional**, local (LM Studio o compatible con OpenAI) o en la nube (Gemini, Claude): resumir, traducir y preguntar a tus documentos.
- **Audio**: limpieza de ruido, transcripción con Whisper y resumen.
- **Reglas automáticas**, duplicados, verificación de ficheros, página web para el móvil y extensión para Edge y Chrome.

Todo está explicado en el [manual](docs/MANUAL.md).

## Compilar en Windows

Hace falta Windows 10 22H2 u 11, el SDK de .NET 10 o posterior y el runtime de WebView2.

```
dotnet build Anaquel.sln
dotnet run --project src/Anaquel.App
```

- La configuración, los índices y el registro se guardan en `%LOCALAPPDATA%\Anaquel`, y el Inbox en `%USERPROFILE%\.anaquel\Inbox`.
  Para probar sin tocar esos datos, define `ANAQUEL_DATA` y `ANAQUEL_INBOX` con otras carpetas.
- La transcripción necesita el runtime de Visual C++ 14.40 o posterior instalado en Windows
  ([x64](https://aka.ms/vs/17/release/vc_redist.x64.exe), [ARM64](https://aka.ms/vs/17/release/vc_redist.arm64.exe)).
- ffmpeg, DeepFilterNet y el modelo de Whisper se descargan desde Configuración › Audio o con `tools/Install-AudioTools.ps1`.
- `tools/Publish-Anaquel.ps1` prepara los paquetes x64 y ARM64, con instalador si tienes Inno Setup 6. Para que el paquete x64
  lleve su propio runtime de Visual C++, copia `msvcp140.dll`, `vcruntime140.dll` y `vcruntime140_1.dll` en `assets/vcredist/x64`.

## Estructura

| Carpeta | Contenido |
| --- | --- |
| `src/Anaquel.App` | Aplicación de Windows (WPF) |
| `src/Anaquel.Search` | Índices, búsqueda, extractores de texto y operaciones con PDF |
| `src/Anaquel.Feeds`, `src/Anaquel.Ai`, `src/Anaquel.Audio` | Feeds, modelos de lenguaje y audio |
| `src/Anaquel.Remote` | Página web para el móvil |
| `extension` | Extensión para Edge y Chrome |
| `tests` | Pruebas de consola, por ejemplo `dotnet run --project tests/PdfPagesSmoke` |
| `Linux` | Prototipo para KDE: núcleo .NET 8 e interfaz Qt 6. Véase [Linux/README.md](Linux/README.md) |

## Licencia

Copyright © 2026 RFOG.

Anaquel es software libre: puedes redistribuirlo y modificarlo bajo los términos de la Licencia Pública General de GNU
publicada por la Free Software Foundation, ya sea la versión 3 o, a tu elección, cualquier versión posterior
(GPL-3.0-or-later). Se distribuye sin ninguna garantía. Texto completo en [LICENSE](LICENSE).

Los componentes de terceros conservan sus licencias: véase [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Anaquel es un proyecto independiente, sin relación con DEVONthink ni con sus autores.
