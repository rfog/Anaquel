# Avisos de terceros

Anaquel se distribuye bajo la licencia GPL-3.0-or-later (véase [LICENSE](LICENSE)). Incluye o usa los componentes
siguientes, cada uno bajo su propia licencia.

## Incluidos en este repositorio

Todo está en `assets/pdfjs/` (distribución de PDF.js 6.3.289) y conserva sus ficheros de licencia.

| Componente | Licencia | Fichero de licencia |
| --- | --- | --- |
| PDF.js (Mozilla) | Apache-2.0 | `assets/pdfjs/LICENSE` |
| CMaps de Adobe | BSD-3-Clause | `assets/pdfjs/web/cmaps/LICENSE` |
| Perfil ICC CGATS001 | CC0-1.0 | `assets/pdfjs/web/iccs/LICENSE` |
| Fuentes Foxit (PDFium) | BSD-3-Clause | `assets/pdfjs/web/standard_fonts/LICENSE_FOXIT` |
| Fuentes Liberation (Red Hat) | GPL-2.0 con excepciones para fuentes | `assets/pdfjs/web/standard_fonts/LICENSE_LIBERATION` |
| JBIG2 (PDFium) | BSD-3-Clause | `assets/pdfjs/web/wasm/LICENSE_JBIG2` |
| OpenJPEG | BSD-2-Clause | `assets/pdfjs/web/wasm/LICENSE_OPENJPEG` |
| qcms | MIT | `assets/pdfjs/web/wasm/LICENSE_QCMS` |
| QuickJS (compilado a wasm) | MIT | Sin fichero propio en la distribución de PDF.js |
| Adaptadores wasm de PDF.js | Apache-2.0 | `assets/pdfjs/web/wasm/LICENSE_PDFJS_*` |

Las fuentes Liberation son ficheros independientes que el visor carga como datos: se distribuyen junto a Anaquel, no
forman parte de él y siguen bajo su propia licencia. Su código fuente está en
<https://github.com/liberationfonts/liberation-fonts>.

## Paquetes NuGet

No están en el repositorio: se descargan al compilar. Lista generada de la restauración de los proyectos de Windows y Linux;
cuando un paquete sale con dos versiones, cada sistema usa la suya.

| Paquete | Versión | Licencia |
| --- | --- | --- |
| AngleSharp | 1.7.2 | MIT |
| AngleSharp.Css | 1.0.2 | MIT |
| HtmlSanitizer | 9.2.1039 | MIT |
| J2N | 2.1.0 | Apache-2.0 |
| Lucene.Net | 4.8.0-beta00017 | Apache-2.0 |
| Lucene.Net.Analysis.Common | 4.8.0-beta00017 | Apache-2.0 |
| Lucene.Net.Highlighter | 4.8.0-beta00017 | Apache-2.0 |
| Lucene.Net.Memory | 4.8.0-beta00017 | Apache-2.0 |
| Lucene.Net.Queries | 4.8.0-beta00017 | Apache-2.0 |
| Lucene.Net.QueryParser | 4.8.0-beta00017 | Apache-2.0 |
| Lucene.Net.Sandbox | 4.8.0-beta00017 | Apache-2.0 |
| Markdig | 0.37.0 | BSD-2-Clause |
| MaterialDesignColors | 5.3.2 | MIT |
| MaterialDesignThemes | 5.3.2 | MIT |
| Microsoft.Extensions.AI.Abstractions | 10.2.0 | MIT |
| Microsoft.Extensions.Configuration.Abstractions | 8.0.0 | MIT |
| Microsoft.Extensions.DependencyInjection | 6.0.0 | MIT |
| Microsoft.Extensions.DependencyInjection | 8.0.0 | MIT |
| Microsoft.Extensions.DependencyInjection.Abstractions | 6.0.0 | MIT |
| Microsoft.Extensions.DependencyInjection.Abstractions | 8.0.0 | MIT |
| Microsoft.Extensions.Logging | 6.0.0 | MIT |
| Microsoft.Extensions.Logging | 8.0.0 | MIT |
| Microsoft.Extensions.Logging.Abstractions | 6.0.0 | MIT |
| Microsoft.Extensions.Logging.Abstractions | 8.0.0 | MIT |
| Microsoft.Extensions.Options | 6.0.0 | MIT |
| Microsoft.Extensions.Options | 8.0.0 | MIT |
| Microsoft.Extensions.Primitives | 8.0.0 | MIT |
| Microsoft.Web.WebView2 | 1.0.4258.31 | BSD-3-Clause |
| Microsoft.Xaml.Behaviors.Wpf | 1.1.77 | MIT |
| NAudio.Core | 2.2.1 | MIT |
| NAudio.WinMM | 2.2.1 | MIT |
| PdfPig | 0.1.16 | Apache-2.0 |
| PDFsharp | 6.1.1 | MIT |
| PuppeteerSharp | 20.2.4 | MIT |
| ReverseMarkdown | 6.2.1 | MIT |
| SmartReader | 0.11.1 | Apache-2.0 |
| System.IO.Pipelines | 10.0.10 | MIT |
| System.Text.Encoding.CodePages | 10.0.10 | MIT |
| System.Text.Encodings.Web | 10.0.10 | MIT |
| System.Text.Json | 10.0.10 | MIT |
| Whisper.net | 1.9.1 | MIT |
| Whisper.net.Runtime | 1.9.1 | MIT |
| Whisper.net.Runtime.Metal | 1.9.1 | MIT |
| Whisper.net.Runtime.Vulkan | 1.9.1 | MIT |

## Interfaz de Linux

Enlaza con bibliotecas del sistema, que no se distribuyen aquí: Qt 6 (LGPL-3.0, y GPL-3.0 en algunos módulos) y KDE
Frameworks 6 (LGPL). La vista previa carga Okular (GPL) como componente si está instalado.

## Herramientas externas (no se distribuyen)

Se instalan o descargan aparte, cada una bajo su licencia: FFmpeg, DeepFilterNet, los modelos de Whisper (whisper.cpp), Calibre,
Chromium y, en Linux, Tesseract, Poppler, ImageMagick, LibreOffice y rclone. El runtime de WebView2 y el de Visual C++ son
componentes de Microsoft instalados en el sistema.

## Marcas

DEVONthink, Calibre y otros nombres citados son marcas de sus propietarios. Anaquel es un proyecto independiente, sin relación
con ellos.
