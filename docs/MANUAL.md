# Manual de Anaquel

Anaquel es un gestor de documentos para Windows en el que **tus ficheros siguen siendo ficheros normales** en tus carpetas. Lo que añade es una forma rápida de **recibir, buscar, archivar y trabajar** con ellos. Este manual explica todo lo que hace, sin tecnicismos. Si te pierdes, empieza por «Un día normal» y luego busca lo que necesites en el índice.

> Este manual se actualiza con cada cambio del programa. Versión descrita: **2.5.0**.

## Índice
1. [Conceptos básicos](#1-conceptos-básicos)
2. [La ventana principal](#2-la-ventana-principal)
3. [Un día normal](#3-un-día-normal)
4. [Buscar](#4-buscar)
5. [Archivar y organizar](#5-archivar-y-organizar)
6. [Trabajar con PDF](#6-trabajar-con-pdf)
7. [Crear documentos a partir de otros](#7-crear-documentos-a-partir-de-otros)
8. [Preguntar a tus documentos (IA)](#8-preguntar-a-tus-documentos-ia)
9. [Feeds (lector de noticias)](#9-feeds-lector-de-noticias)
10. [Capturar cosas rápido](#10-capturar-cosas-rápido)
11. [Audio](#11-audio)
12. [Reglas automáticas](#12-reglas-automáticas)
13. [Mantenimiento](#13-mantenimiento)
14. [Usarlo desde el móvil](#14-usarlo-desde-el-móvil)
15. [DEVONthink del Mac](#15-devonthink-del-mac)
16. [Configuración](#16-configuración)
17. [Atajos de teclado](#17-atajos-de-teclado)
18. [Si algo falla](#18-si-algo-falla)

---

## 1. Conceptos básicos

- **Base**: una carpeta de tu disco que le dices a Anaquel que gestione (por ejemplo «Documentos» o «Libros»). No se copia ni se mueve nada: Anaquel la muestra tal cual. Puedes tener todas las que quieras.
- **Inbox** (bandeja de entrada): una carpeta especial donde cae todo lo nuevo —capturas, PDF de feeds, resúmenes, transcripciones, lo que descargues…— para que lo revises y lo **archives** después en su sitio. Por defecto está en `Usuario\.anaquel\Inbox` y se puede cambiar.
- **Índice**: una «guía» de cada base que permite buscar por el **contenido** de los documentos, no solo por el nombre. Se crea y se actualiza **a propósito** (botón Índices); Anaquel nunca indexa por su cuenta mientras navegas.
- **Documento derivado**: el que sale de otro (un resumen, una traducción, un PDF con OCR…). Anaquel recuerda de cuál viene y te lo enseña (ver «Documentos relacionados»).

## 2. La ventana principal

La versión del programa aparece en el título de la ventana. De izquierda a derecha:

- **Barra lateral de iconos**: Inbox, Feeds, procesar audios, preguntar a tus documentos, buscar duplicados, verificar ficheros, anotar PDF, **anotaciones de los PDF**, Traductor, y abajo Registro, Configuración, **Manual (F1)** y «Acerca de».
- **Árbol**: Inbox, **DEVONthink** (si lo activas, ver 15), **Favoritos**, **Búsquedas** guardadas, Feeds y una rama por cada base.
- **Lista de ficheros**: la carpeta que estás viendo, en columnas (nombre, fecha, tipo, tamaño) o en iconos. Pulsa una cabecera para ordenar.
- **Vista previa**: el documento seleccionado (PDF, imagen, texto, Markdown, ePub con su formato, páginas web guardadas…). Un Markdown con dos o más títulos y los ePub llevan un botón **Contenido** en la barra del título, que se queda arriba aunque bajes: abre la lista de títulos o capítulos sobre el texto y, al elegir uno, salta allí y se cierra (Esc o un clic fuera también la cierran). Las notas Markdown del Inbox, igual que los PDF, se reabren por donde las dejaste.
- **Barra superior**: añadir/quitar base, índices, actualizar todos los índices, captura web, nota de audio, reglas, disposición (horizontal/vertical, útil en tableta) y la chuleta de atajos. A la derecha, el **buscador**.
- **Barra de acciones** sobre la lista: Subir, Mover, Copiar, Ir a, Deshacer, Favorito, y los botones de documento (Resumir, PDF, OCR, OCR a PDF, Traducir a mismo formato, Girar o extraer páginas).

Debajo de la vista previa aparece **Documentos parecidos** (ver 4).

## 3. Un día normal

1. Lo que va llegando (descargas, capturas, notas) cae en el **Inbox**.
2. Abres el Inbox, miras el primero (vista previa) y pulsas **Ctrl+Mayús+M** (mover). Anaquel te propone las carpetas donde hay documentos parecidos; eliges con Intro.
3. Se selecciona solo el siguiente. Repites hasta vaciar el Inbox.
4. Si te equivocas: **Ctrl+Mayús+Z** deshace.
5. Cuando quieres encontrar algo, escribes en el buscador de arriba a la derecha.

## 4. Buscar

- **Buscador principal**: escribe palabras; deben aparecer todas (sin importar acentos ni mayúsculas). Elige dónde buscar: *todas las bases*, *solo esta base* o *solo esta carpeta*. El botón de interrogación explica la sintaxis (frases entre comillas, `OR`, `-excluir`, `zor*`, `ext:pdf`…).
- **Resultados**: con fragmentos resaltados. En un PDF, la vista previa salta a la primera coincidencia; **F3** / **Mayús+F3** recorren las demás.
- **Buscar dentro del documento** (Ctrl+F): cuando ves un texto, un Markdown, una página web, un ePub o un documento de Office, hay un botón **Buscar** (con la lupa) junto a «Edición» en la barra de Lectura/Edición; los documentos que no tienen esa barra (una página web, un ePub, un fichero fuera del Inbox) muestran una línea con solo ese botón. Al pulsarlo, o con Ctrl+F, baja el cajetín de búsqueda; al pulsarlo otra vez (o con Esc dos veces: la primera borra lo escrito) se recoge y desaparecen las marcas. Mientras está abierto sigue abierto al cambiar de documento. Marca todas las coincidencias (sin distinguir mayúsculas ni acentos), dice «2 de 4» y Intro / F3 pasan a la siguiente (Mayús+Intro / Mayús+F3, a la anterior). También funciona mientras **editas** un texto o un RTF (la coincidencia queda seleccionada). Si cambias de documento con algo escrito en el cajetín, se busca lo mismo en el nuevo. Los PDF tienen su propio buscador en el visor.
- **Buscar solo en lo seleccionado**: en el desplegable de dónde buscar, junto a «Todas las bases», «Solo esta base» y «Solo esta carpeta», hay «**Solo lo seleccionado**». Selecciona varios ficheros o carpetas (Ctrl o Mayús) y busca: solo se mira dentro de ellos (una carpeta seleccionada cuenta con todo lo que contiene). Tienen que estar en la misma base. Si no hay nada seleccionado, te avisa. Con los resultados a la vista, «seleccionado» son los resultados que marques, así puedes afinar una búsqueda dentro de unos cuantos.
- **Búsquedas guardadas**: el marcador junto a la lupa guarda la consulta; aparece bajo «Búsquedas» en el árbol y se vuelve a ejecutar al pulsarla.
- **Buscar por nombre** (**Ctrl+Mayús+F**): solo por el nombre o la ruta, muy rápido, incluso en ficheros que están solo en la nube.
- **Documentos parecidos**: bajo la vista previa hay una tira «Documentos parecidos». Pulsa para desplegarla: muestra hasta 8 documentos de tus bases que se parecen al que estás viendo. Doble clic para ir a uno. Necesita los índices al día.
- **Anotaciones de los PDF**: ver 6.

## 5. Archivar y organizar

- **Mover / Copiar / Ir a** (Ctrl+Mayús+M / C / G): abren un selector de carpetas con **favoritas**, **recientes** y **sugerencias por parecido**. También puedes arrastrar y soltar.
- **Favoritos**: la estrella de la barra (o Ctrl+D en el selector) ancla una carpeta para tenerla a mano.
- **Deshacer** (Ctrl+Mayús+Z): las últimas 30 operaciones.
- **Menú del botón derecho**: abrir, mostrar en el Explorador, cortar/copiar/pegar, cambiar nombre, eliminar (va a la Papelera), **Nuevo ▸ carpeta / documento de texto / Markdown**, y las acciones de documento.
- **Poner como nombre** (Ctrl+Alt+I): selecciona un texto en la vista previa (el título de un PDF, por ejemplo) y se usa como nombre del fichero.
- **Editar textos**: los `.txt`, `.md`, `.log` y `.rtf` del Inbox se pueden editar en el propio panel (Lectura/Edición, Ctrl+S). El `.rtf` tiene barra de formato.
- **Enlaces a documentos** (botón derecho ▸ «Copiar enlace al documento»): da un enlace `anaquel://doc/…` que puedes pegar en una nota Markdown (hay una versión ya escrita como enlace Markdown). Al pulsarlo en la vista previa de la nota —o desde cualquier otro programa que sepa abrir enlaces— Anaquel abre el documento: lo muestra en su carpeta, o, si es un PDF y el enlace lleva página, lo abre en esa página. El enlace **sigue al documento** aunque lo muevas o le cambies el nombre; si se borra, avisa de que ya no está. Windows asocia estos enlaces a Anaquel la primera vez que lo abres.
- **Documentos relacionados** (botón derecho): si un fichero viene de otro (o tiene derivados), puedes saltar al original o a sus derivados. Sigue funcionando aunque muevas o renombres.

## 6. Trabajar con PDF

- **Anotar desde la vista previa**: cuando tienes un PDF a la vista, sobre él aparece una barra pequeña con **Anotar** y **En ventana**. «Anotar» despliega ahí mismo la barra de anotaciones (resaltar, subrayar, tachar, texto, dibujo) sin abrir otra ventana; el botón de guardar de esa barra escribe en el propio PDF. «Terminar» (o elegir otro fichero, o abrir una búsqueda o un feed) cierra el modo anotar y, si hay cambios sin guardar, pregunta si guardarlos. «En ventana» abre el visor grande de abajo. Un PDF enorme (más de 400 MB) se abre siempre en la ventana.
- **Anotar PDF** (botón del lápiz en la barra lateral): abre el PDF en un visor con resaltador, subrayado, tachado, texto libre, dibujo a mano y búsqueda. Las anotaciones se **guardan en el propio PDF**, así que se ven en cualquier otro programa. Con lápiz (tableta) el resaltador sigue el texto.
- **Recuerda por dónde ibas**: los PDF del Inbox se reabren en la página donde los dejaste (y las notas Markdown del Inbox, en el párrafo).
- **Girar o extraer páginas** (botón de la barra): muestra las miniaturas. Puedes:
  - girar páginas (izquierda, derecha, 180°),
  - **extraer** las seleccionadas a un PDF nuevo en el Inbox,
  - **reordenar**: arrastra las miniaturas con el ratón (o dedo/lápiz) a su nuevo sitio —se coloca antes o después de la página sobre la que sueltas, según la mitad—, o usa las flechas ← →. Puedes arrastrar varias a la vez si las tienes seleccionadas. También puedes **quitar** páginas y **guardar el nuevo orden** como `Nombre (reordenado).pdf` (botón del disquete). El original nunca se modifica. Si cierras la ventana con el orden sin guardar, te pregunta si quieres guardarlo.
- **Unir PDF**: selecciona dos o más PDF, botón derecho ▸ **Unir los PDF seleccionados…**. Ordénalos, ponle nombre y se crea el PDF unido en el Inbox. Las anotaciones se conservan.
- **Anotaciones del PDF** (botón derecho ▸ «Anotaciones del PDF»): extrae las anotaciones a un Markdown (con el texto que cada resaltado cubre) o las páginas con anotaciones a un PDF.
- **Todas las anotaciones** (botón de bocadillo con líneas en la barra lateral): una lista con las anotaciones de **todos los PDF** de la carpeta abierta, del Inbox o de todas las bases. Elige qué leer: la carpeta abierta, el Inbox, **solo las bases que marques** (botón de la lista con marcas; útil para dejar fuera las bibliotecas enormes de referencia) o todas. Filtra por clase (resaltados, notas…), escribe para buscar dentro del texto, doble clic para abrir el PDF **en esa página**, y el botón de exportar guarda lo que ves como un Markdown en el Inbox, con un enlace a cada PDF y a cada página para volver a ellos desde la nota. Casilla **«Solo las nuevas»**: deja a la vista solo las anotaciones que han aparecido desde la última exportación (las demás siguen ahí, solo se ocultan). Al exportar todo lo nuevo (sin filtros de texto ni de clase y con la lectura terminada), esas anotaciones quedan marcadas como vistas y la próxima exportación solo llevará lo que aparezca después. El botón del ojo con una marca las da todas por vistas sin exportar. Si anotas más un PDF, solo sus anotaciones nuevas cuentan como nuevas. La primera lectura tarda (en toda la biblioteca, horas; se puede parar y continuar, y lo leído se recuerda en este equipo); después solo se leen los PDF nuevos o cambiados. Si una versión nueva de Anaquel cambia lo que sabe leer, la memoria antigua se descarta sola y se vuelve a leer todo una vez.
- **PDF firmados o protegidos**: Anaquel no los modifica; te ofrece trabajar sobre una copia o te pide la contraseña.

## 7. Crear documentos a partir de otros

Todos dejan el resultado en el **Inbox** y lo enlazan con el original:

- **Resumir**: resumen con IA, editable, guardado como `… - resumen.md`.
- **Crear PDF**: convierte un documento (texto, HTML, imagen…) en PDF.
- **OCR**: lee el texto de una imagen o un escaneado. Si un PDF tiene páginas escaneadas **de lado o boca abajo**, Anaquel lo nota (el texto sale sin sentido) y las lee giradas; con «OCR a PDF», además, el PDF nuevo las muestra derechas. Una página casi sin texto (una portada, una foto) se deja como está.
- **Idiomas del OCR**: Configuración ▸ OCR muestra los idiomas que Anaquel ofrece (español, inglés, francés, alemán, italiano, portugués y neerlandés), si Windows tiene su paquete instalado y, si falta, un botón que copia el comando para instalarlo (en un PowerShell abierto como administrador). Puedes tener **hasta tres idiomas activos a la vez**: para cada documento Anaquel lee su primera página con cada uno y se queda con el que mejor encaja; cada idioma activo es una lectura más por documento y los parecidos (español, portugués, italiano) se confunden más, por eso el tope. Para un documento suelto en otro idioma (un PDF en alemán, por ejemplo) usa el botón derecho ▸ **«OCR en un idioma concreto»**: eliges el idioma y si quieres reconocer el texto o hacer el PDF con texto, sin activarlo ni gastar lecturas de detección. Otros paquetes de OCR que ya tengas instalados en Windows (polaco, japonés…) aparecen también ahí. Catalán no tiene paquete de OCR en Windows: el de español lo lee, perdiendo algunos acentos.
- **OCR a PDF**: crea un PDF **con texto buscable** a partir de un escaneado. Si seleccionas una **carpeta de páginas escaneadas**, las une en un único PDF ordenado, con capas que lo hacen mucho más pequeño, y te deja elegir el grosor del texto y la calidad.
- **Traducir a mismo formato**: traduce al español con IA y deja `Nombre_ES.ext` en el Inbox **con el mismo formato que el original**: una página web (`.html`) sigue siendo una página, con sus imágenes, enlaces y estilo; un texto (`.txt`) sigue siendo texto (con sus saltos de línea y párrafos) y un `.md` sigue siendo Markdown (títulos, listas, tablas, citas, código y direcciones de los enlaces quedan intactos). Solo se traduce el texto, no la maquetación. Al final se añade una nota diciendo con qué IA y desde qué idioma. Los demás formatos (PDF, Word, ePub…) no se pueden reescribir por dentro: salen como `Nombre_ES.pdf`, maquetados de nuevo a partir de su texto. Si el texto ya está en español, no hace nada. El mismo botón cancela la traducción en curso.
- **Convertir a ePub (con Calibre)**: botón derecho sobre uno o varios ficheros ▸ «Convertir a ePub (Calibre)». Necesita Calibre instalado (calibre-ebook.com); si no lo está, la entrada sale apagada. Sirve para lo que Calibre lee: PDF, Word (`.docx`), `.odt`, `.rtf`, `.mobi`, `.azw3`, `.fb2`, páginas web (`.html`), texto (`.txt`) y Markdown (`.md`), entre otros. Con **un solo fichero**, o con ficheros **de distintos tipos**, hace un ePub por cada uno en el Inbox (`Nombre.epub`). Si eliges **varios ficheros del mismo tipo**, Anaquel te pregunta si quieres **un solo ePub** con todos (en el orden de la lista, con un capítulo por fichero en el índice) o **uno por fichero**. Es lento con libros grandes; volver a elegir la entrada mientras trabaja lo cancela. El original no se toca.
- **Captura web**: descarga un artículo de una dirección y lo guarda como PDF y/o Markdown. La ventana se cierra sola al guardar (el aviso queda en la barra de estado); si falla, se queda abierta con el motivo para corregir la dirección. «Cerrar» y Esc también la cierran.
- **Anotaciones a Markdown**: ver 6.

## 8. Preguntar a tus documentos (IA)

El botón del bocadillo con interrogación. Escribes una pregunta, Anaquel busca los pasajes relevantes en tus documentos y la IA responde **citando de dónde sale** cada cosa. Puedes preguntar a toda una búsqueda, a una carpeta o solo a los ficheros que tengas seleccionados. La respuesta se puede guardar como nota. Necesita una IA configurada (ver 16); con una IA en la nube, los pasajes salen de tu equipo.

## 9. Feeds (lector de noticias)

La rama **Feeds** del árbol es un lector de RSS. Cada fuente aparece debajo; las entradas van de la más antigua a la más reciente.

- Teclas: **J** siguiente, **K** anterior, **Espacio** baja y pasa a la siguiente, **M** leída/no leída, **W** descargar el artículo completo, **F** guardar en el Inbox como HTML, **P** guardar como PDF, **S** resumir, **T** traducir, **O** abrir el original, **R** recargar, **G / Mayús+G** primera/última, **Mayús+A** marcar todo como leído. La chuleta está en el botón «?».
- Lo leído se comparte entre tus equipos si usas la configuración compartida.
- Botón derecho sobre Feeds ▸ **Añadir feed…**. El estilo de los artículos se elige con el botón derecho sobre ellos.

## 10. Capturar cosas rápido

- **Nota de audio** (micrófono de la barra superior): graba mientras la ventanita está abierta y deja en el Inbox un `.wav` y su **transcripción** (opcionalmente con resumen).
- **Ctrl+Alt+N**: guarda en el Inbox lo que tengas seleccionado en cualquier programa (o el portapapeles) como nota, con su origen.
- **Ctrl+Alt+P**: captura de pantalla, entera o una zona que arrastras.
- **Ctrl+Alt+W**: muestra u oculta Anaquel desde cualquier sitio.
- **Carpeta monitorizada**: todo lo que caiga en la carpeta que elijas (p. ej. Descargas) pasa solo al Inbox.

## 11. Audio

Botón de ondas de la barra lateral. Procesa los audios de una carpeta: limpia el ruido, **transcribe** con Whisper (en tu equipo) y puede **resumir**. Todo va al Inbox; el original va a la Papelera si todo salió bien. Las herramientas se descargan desde Configuración › Audio.

## 12. Reglas automáticas

Configuración › Reglas. Cada regla tiene **condiciones** (tipo de fichero, el nombre contiene, el texto contiene, tamaño, antigüedad…) y una **acción**:

- Mover, Copiar o Renombrar (el destino y el nombre admiten año, mes, etc.).
- **OCR a PDF, Resumir o Traducir (mismo formato)**: crean un documento nuevo y dejan el original donde está (son lentas y se hacen de una en una).
- **Transcribir**: convierte un audio en texto con Whisper, en tu equipo, y deja `nombre.md` junto al audio (o en la carpeta que elijas). Sirve con las notas de voz del iPhone (`.m4a`), de WhatsApp (`.opus`, `.ogg`), de Android y con casi cualquier audio o vídeo. Si en Configuración ▸ Audio está marcado «… y poner también un resumen», el resumen de la IA va delante del texto. Un audio que ya tiene su transcripción no se transcribe otra vez. Necesita las herramientas de audio (Configuración ▸ Audio ▸ Descargar herramientas). Con «aplicar al llegar al Inbox» y las extensiones `m4a, opus, ogg`, una nota de voz que mandes desde el móvil (ver 14) acaba transcrita sola.

Se ejecutan a mano con el botón ▶ sobre lo que tengas seleccionado (todas las activas), o **solas** cuando algo llega al Inbox. Con el **botón derecho** sobre el ▶ aparece la lista de reglas para ejecutar **solo una** (también una desactivada).

## 13. Mantenimiento

- **Índices**: crear y actualizar. En bases enormes, «nombres primero» permite buscar por nombre enseguida y completar el contenido después, con pausa y reanudación.
- **Duplicados**: encuentra copias idénticas (por contenido), conserva la que elijas y manda el resto a la Papelera. Puedes marcar duplicados como «permitidos».
- **Casi iguales** (botón «Casi iguales…» dentro de Duplicados): encuentra documentos que tienen casi el mismo texto aunque no sean copias exactas: el mismo texto con otro nombre, retocado, en otro formato (PDF, ePub, Word…) o escaneado de nuevo. Compara el texto que ya guardan los índices, así que no abre los ficheros. Eliges dónde buscar y cuánto tienen que parecerse: «casi idénticos» (85 %), «mismo texto con retoques» (65 %, lo normal) u «otro escaneado u otro formato» (40 %, encuentra más pero también avisos que no son copias). La primera vez tarda (lee el texto de cada documento; se puede parar y continuar) y después solo mira lo nuevo o cambiado. Cada grupo muestra el porcentaje de parecido de cada documento con el más grande. Puedes abrirlos para compararlos, seleccionar los sobrantes (conservando el más grande, el más reciente o el más antiguo) y enviarlos a la Papelera; siempre se queda uno de cada grupo y se avisa de que «casi iguales» no es «iguales». Los textos muy cortos (menos de unas cien palabras) no se comparan.
- **Verificar ficheros**: avisa de ficheros nuevos, borrados, cambiados de tamaño o de fecha respecto a la última vez, por si algo se ha estropeado.
- **Limpiar datos huérfanos** (Configuración ▸ Sincronizar, abajo): Anaquel recuerda por qué página ibas en los **últimos 100 PDF** del Inbox y de qué original viene cada resumen o traducción. Si borras ficheros fuera de Anaquel, quedan apuntes sobrantes; el botón dice cuántos hay y los quita si aceptas. No toca nada de carpetas que no estén disponibles en este equipo.
- **Registro**: qué ha hecho Anaquel y los errores.
- **Caché**: copia plana de lo que Anaquel genera, opcional.

## 14. Usarlo desde el móvil

Configuración › Web activa una pequeña página (solo lectura, protegida con contraseña, solo en tu red local) para buscar y leer tus documentos desde el navegador del teléfono. Para usarla fuera de casa, usa una VPN; no abras puertos a internet.

La página está pensada para el dedo: botones grandes, la búsqueda arriba y, en el teléfono y en la tableta en vertical, el documento ocupa toda la pantalla con «Volver» para regresar a los resultados. En una pantalla táctil el texto se lee con letra grande y normal (en el ordenador, con la de ancho fijo). En la tableta en horizontal, resultados a la izquierda y documento a la derecha.

**Leer un PDF tal cual**: en la vista previa de un PDF aparece **«Abrir PDF»**, que lo abre en otra pestaña con su aspecto original (el mismo visor que usa Anaquel para anotar, pero solo para leer: con páginas, zoom, índice y buscador), ya buscando las palabras de tu búsqueda. No hace falta descargarlo entero: se van trayendo solo los trozos de las páginas que miras, así que una revista de 100 MB empieza a verse enseguida, también por la VPN. Si usas el buscador del visor, eso sí, tiene que leer el texto de todo el documento. Como el PDF acaba en el dispositivo, el botón solo sale con «Permitir descargas» activado en Configuración › Web.

**Ordenar el Inbox desde el móvil**: con «Permitir ordenar el Inbox desde la web» marcado en Configuración › Web (viene desactivado), la página muestra **«Ordenar el Inbox»** con sus ficheros, el más reciente arriba. Toca uno para leerlo (o «Abrir PDF») y después:

- **Mover…**: arriba salen las carpetas donde ya hay documentos parecidos (las mismas sugerencias que con Ctrl+Mayús+M en el ordenador), luego tus favoritas y las recientes; también puedes escribir parte del nombre de cualquier carpeta de tus bases. Tocar una lo mueve allí.
- **Cambiar nombre**: escribes el nombre nuevo; la extensión (.pdf, .md…) se conserva sola.
- **A la Papelera**: pregunta antes y lo manda a la Papelera de este equipo (nunca lo borra del todo; si el Inbox no está en un disco local, se niega).

Todo pasa igual que si lo hicieras en el ordenador: se reindexa, el documento conserva sus relaciones y su página de lectura, y lo movido se puede deshacer allí con Ctrl+Mayús+Z. Solo funciona con la contraseña, nunca con la clave de envío de los atajos o la extensión, y solo hacia carpetas de tus bases.

### Usar la web con HTTPS (conexión cifrada)

Por defecto la web de Anaquel va sin cifrar (dentro de tu red o VPN). Con **HTTPS** la conexión va cifrada y los navegadores permiten cosas que sin él bloquean: instalar la página como app, usar el micrófono y el menú «Compartir» de Android. No hace falta ningún servicio externo:

1. Configuración ▸ Web ▸ **Crear certificado nuevo**. Anaquel crea su propia «autoridad» y un certificado para el nombre de tu equipo, `localhost` y todas sus direcciones IP actuales. Si quieres añadir otra dirección (por ejemplo la del equipo dentro de la VPN), escríbela antes en el cuadro de nombres.
2. Marca **Usar HTTPS** y acepta la configuración. La web pasa a `https://…`.
3. **Instala el certificado una vez en cada dispositivo**: pulsa «Guardar el certificado para los dispositivos…» y llévalo al dispositivo (o abre desde él `https://NOMBRE:8787/ca.cer`; el navegador avisará solo esa primera vez). En **Android**: Ajustes ▸ Seguridad ▸ Cifrado y credenciales ▸ Instalar un certificado ▸ Certificado de CA. En **iPhone o iPad**: abre el fichero, instala el perfil en Ajustes y actívalo en Ajustes ▸ General ▸ Información ▸ Ajustes de certificados de confianza. En **Windows**: doble clic ▸ Instalar certificado ▸ «Entidades de certificación raíz de confianza».
4. **Ya no hay que hacer nada más**. El certificado del equipo dura algo más de dos años (lo máximo que aceptan el iPhone y el iPad) y Anaquel lo **renueva solo** antes de que caduque, y también si cambia la dirección del equipo o añades un nombre en la lista: los dispositivos no notan nada. Para eso Anaquel guarda la clave de su autoridad cifrada en tu usuario de Windows (como las demás claves). Solo «Crear certificado nuevo» obliga a instalarlo otra vez en cada dispositivo.
5. **Si tu certificado es de antes de la versión 1.24.5**, el iPhone y el iPad no lo aceptan y no se puede renovar (Anaquel te avisa al arrancar y en Configuración ▸ Web): crea uno nuevo e instálalo una última vez en los dispositivos.

Las direcciones del marcador, de la extensión y de los atajos pasan a empezar por `https://`.

### Anaquel como app en la pantalla de inicio

La página se puede **instalar como una app**: icono propio, se abre a pantalla completa sin la barra del navegador y, en Android, aparece en el menú **«Compartir»** de las demás apps. Hace falta HTTPS (ver arriba).

- **Android (Chrome o Edge)**: abre la página, entra con tu contraseña y, en el menú ⋮, elige **«Instalar aplicación»** (o acepta el aviso que sale abajo). Desde entonces, en cualquier app (Galería, Archivos, Grabadora, el propio Chrome…) pulsa **Compartir ▸ Anaquel**: los ficheros (fotos, PDF, audios…) van al Inbox, y un enlace o un texto se guarda como nota. Al terminar se abre Anaquel diciendo qué guardó. La primera vez que compartas después de instalarla puede pedirte abrir Anaquel una vez desde su icono.
- **iPhone y iPad (Safari)**: Compartir ▸ **«Añadir a pantalla de inicio»**. Se abre a pantalla completa con su icono; la primera vez pide la contraseña (la app de la pantalla de inicio guarda su sesión aparte de Safari). En iOS una web no puede aparecer en «Compartir»: para eso está el Atajo (abajo).
- Si la sesión ha caducado cuando compartes, la app te pide entrar: lo compartido no se guarda, vuelve a compartirlo.

### Enviar al Inbox desde el móvil y el navegador

Con esto, lo que veas en el móvil o en el navegador del ordenador puede acabar en el Inbox de Anaquel.

**Activarlo (una vez, en el ordenador donde corre Anaquel)**: Configuración ▸ Web. Marca «Permitir enviar ficheros y notas al Inbox», elige el tamaño máximo por fichero y pulsa **Crear una clave de envío nueva**. Copia la clave en ese momento (no se vuelve a mostrar) y acepta la configuración. La dirección de Anaquel es `http://NOMBRE-DEL-EQUIPO:8787` (o la IP del equipo en tu VPN). Hace falta estar en tu red o conectado a la VPN; no abras puertos a internet.

- **Desde la página web del móvil** (lo más simple): abre la dirección, entra con tu contraseña, despliega «Enviar al Inbox», elige los ficheros (fotos, PDF…) y pulsa Subir.
- **Nota de voz**: en la página, despliega «Nota de voz», pulsa **● Grabar**, habla y pulsa **■ Parar**. Puedes escucharla antes de **guardarla en el Inbox** o descartarla. Se guarda como `Nota de voz fecha.m4a` (en Android y Chrome, `.webm`). Con una regla «Transcribir» que se aplique al llegar al Inbox con las extensiones `m4a, webm`, la nota acaba también **convertida en texto** sola, a los pocos segundos. El navegador solo deja usar el micrófono con la conexión segura: hace falta **HTTPS** (ver arriba); sin él la sección lo explica.
- **Nota a mano**: despliega «Nota a mano» y escribe o dibuja con el lápiz (iPad, tableta) o con el dedo. Con lápiz el trazo engorda al apretar y la mano apoyada en la pantalla no pinta. Hay tinta negra, azul y roja, «Deshacer trazo» y «Borrar». «Guardar en el Inbox» la deja como imagen `Nota a mano fecha.png` sobre fondo blanco; si quieres buscar por su texto, una regla «OCR a PDF» para `png` la convierte en un PDF con texto (la letra a mano se reconoce peor que la impresa).
- **Nota rápida, también dictada**: en la misma página, despliega «Nota rápida», pon un título si quieres y escribe o **dicta con el micrófono del teclado** del móvil o la tableta. «Guardar en el Inbox» la deja como `Nota fecha - título.md` (sin título, se llama por sus primeras palabras); en un ordenador, Ctrl+Intro también guarda. Lo que escribes se queda en el navegador hasta que se guarda: si se corta la red o la VPN, la nota sigue ahí para volver a intentarlo, aunque cierres la página.
- **iPhone y iPad, desde el menú «Compartir»** (app Atajos): crea un atajo nuevo («Enviar a Anaquel»); en su ⓘ activa **«Mostrar en la hoja de compartir»** para Archivos, Imágenes y PDF. Añade, por orden: **Obtener nombre** (de la Entrada del atajo); **Obtener detalles de archivos ▸ Extensión del archivo** (de la Entrada del atajo); **Texto** con `Nombre.Extensión` (las dos variables con un punto en medio); **Codificar URL** de ese texto; y **Obtener contenido de URL** con la URL `https://NOMBRE:8787/api/upload?name=` seguida del texto codificado, método **POST**, un encabezado `Authorization` con el valor `Bearer ` (con espacio) y tu clave, y como cuerpo **Archivo** con la Entrada del atajo. Si quieres, termina con **Mostrar notificación** del contenido de la URL (dice con qué nombre se guardó). Después, al compartir algo, elige «Enviar a Anaquel». Las notas de la app Notas de voz llegan como `.m4a`: con la regla «Transcribir», se transcriben solas.
- **Android, desde «Compartir»**: lo más sencillo es instalar la página como app (ver «Anaquel como app»), que aparece en «Compartir» sin nada más. Si prefieres no instalarla, la app gratuita HTTP Shortcuts hace lo mismo: un atajo con método POST a la misma dirección, el encabezado `Authorization: Bearer …` y el cuerpo «Fichero», con la opción de aceptar lo compartido desde otras apps.
- **Navegador del ordenador (Edge o Chrome)**: en la carpeta de instalación de Anaquel hay una carpeta `extension`. En el navegador abre `edge://extensions` (o `chrome://extensions`), activa el modo de desarrollador y pulsa «Cargar descomprimida»; elige esa carpeta. En las opciones de la extensión pon la dirección y la clave. Después, con el botón de la extensión (o con el botón derecho sobre la página) puedes enviar **la página** (como PDF, como Markdown o como los dos), **el texto seleccionado** como nota con su enlace de origen, **un enlace** o **una imagen**.

- **Cualquier navegador (Safari del iPhone, Chrome del móvil, Firefox…), con un marcador**: abre en el navegador `http://NOMBRE-DEL-EQUIPO:8787/compartir` (entra con tu contraseña). Esa página te explica cómo crear un **marcador** cuya dirección es un pequeño código. Desde cualquier página, pulsas ese marcador y te lleva a una pantalla de Anaquel con la página y, si habías seleccionado texto, con el texto (editable). Ahí eliges: guardar la página (PDF, Markdown o los dos), guardar el texto como nota o guardar solo el enlace. No hace falta cuenta de desarrollador ni instalar nada. En iPhone se crea guardando cualquier página como marcador y cambiando su dirección por el código; en Android hay que escribir «Enviar» en la barra de direcciones y elegir el marcador.

Lo que llega aparece en el Inbox como cualquier otro documento, se indexa y se puede archivar. No se aceptan ficheros ejecutables (.exe, .bat, scripts…). Los nombres exactos de las opciones de las apps de móvil pueden variar según su versión.

## 15. DEVONthink del Mac

Si usas DEVONthink en un Mac, Anaquel puede enseñarte sus bases desde Windows, por la red. Aparece una rama **DEVONthink** justo debajo del Inbox, con tus bases de datos y, al desplegarlas, sus grupos. **Solo lee**: lo que hace Anaquel con los ficheros (mover, cambiar el nombre, OCR, reglas, arrastrar…) no llega a DEVONthink.

- Al elegir una base o un grupo, la lista del centro muestra lo que contiene: primero los grupos (también los inteligentes) y luego los documentos, con su tipo y su fecha. **Doble clic** o **Intro** en un grupo entra en él. Con la flecha de arriba, o con la tecla de borrar hacia atrás, vuelves al grupo de antes.
- Al seleccionar un documento, la **vista previa** muestra su **texto**, que te manda DEVONthink. No se ve el documento original con su formato (el fichero está en el Mac). Una imagen o un PDF escaneado sin texto no tienen nada que mostrar.
- Mientras ves DEVONthink, el **buscador** de arriba busca en DEVONthink, con su forma de buscar: en la base o el grupo que estás viendo, o en todas las bases si estás en la rama «DEVONthink». Cada resultado dice en qué base y grupo está. Si borras la búsqueda y pulsas Intro, vuelves al contenido.
- Con el botón derecho sobre un registro puedes copiar su enlace de DEVONthink (`x-devonthink-item://…`) o entrar en el grupo. Sobre la rama del árbol puedes volver a leerla (si cambiaste algo en el Mac) o ir a su configuración.
- Los botones de documento (Resumir, PDF, OCR…) se apagan mientras ves DEVONthink.

**Cómo activarlo** (Configuración › DEVONthink):
1. En el Mac, activa el **servidor MCP** en los ajustes de DEVONthink y copia su **token**.
2. En Anaquel, marca «Mostrar la rama DEVONthink», escribe el **nombre o la IP del Mac** (en casa, o su IP de la VPN si estás fuera), el puerto (8420 de serie) y el token, que se guarda cifrado en este equipo.
3. Pulsa **Probar y leer bases**: te dice si conecta y te deja elegir qué bases se ven en el árbol.

El Mac tiene que estar encendido y despierto, con DEVONthink abierto: Anaquel no puede abrirlo desde Windows, y si no responde te lo dice. La conexión no va cifrada, así que úsala solo en tu red de casa o por la VPN, **nunca abriendo el puerto a internet**. Este ajuste es de cada equipo: no viaja con la configuración compartida.

## 16. Configuración

El engranaje de la barra lateral. Por pestañas: General (Inbox, carpeta monitorizada, bandeja, inicio con Windows), Apariencia (tema claro/oscuro, colores, fuente), Atajos, Búsqueda, Índices, Feeds, IA (modelos por tarea: resumir, traducir, preguntar; si el de una tarea no responde se usa el de por defecto, y con la casilla «Preguntar antes de pasar al modelo por defecto», marcada de serie, Anaquel te pregunta primero: útil si el local es el de la tarea y el de por defecto es de pago. Si dices que no, esa tarea da error y no se gasta nada; en una tanda solo pregunta una vez), Audio, OCR, Markdown (CSS), Reglas, Web, **DEVONthink** (ver 15) y **Sincronizar**, que guarda la configuración en una carpeta compartida para usar varios equipos. Cada equipo publica solo lo que ha cambiado él: si en uno pones, por ejemplo, la carpeta del audio procesado, otro equipo que tenga esa carpeta vacía no la borra al guardar sus propios ajustes (hace falta la versión 1.24.2 o posterior en todos los equipos). Desde la 1.24.3, Windows tampoco borra los ajustes que guarda la versión de Mac (o una versión más nueva) aunque él no los entienda: los deja tal cual al guardar los suyos.

La **IA** puede ser local (LM Studio) o en la nube (Gemini, Claude). Las claves se guardan cifradas en tu equipo.

Con LM Studio, Anaquel usa de serie su API propia (casilla «LM Studio: usar su API propia» en Configuración › IA). Así puede decirle al modelo cuánto «pensar» en cada tarea, y avisa con un error si una respuesta se corta por larga en vez de darla a medias. Algunos modelos traen ya sus ajustes:

- **Gemma 4**: no piensa al resumir ni al traducir (va mucho más rápido) y sí al preguntar a tus documentos. Usa siempre temperatura 1,0, porque con una más baja se queda repitiendo frases.
- **gpt-oss**: piensa con nivel «medio». Con «bajo», los resúmenes salían con fechas mal o datos al revés.

Si un modelo no admite el ajuste, verás el error de LM Studio en vez de un resultado. Desmarca la casilla solo si tu servidor no es LM Studio (por ejemplo, Ollama). Al traducir, la IA tiene además una instrucción nueva: conservar tal cual las llamadas de nota, las cifras, las fechas y las referencias entre corchetes o paréntesis, y no inventarse el título en español de una obra si no está segura de él.

## 17. Atajos de teclado

| Atajo | Qué hace |
|---|---|
| Ctrl+Mayús+M / C / G | Mover / Copiar / Ir a una carpeta |
| Ctrl+Mayús+Z | Deshacer |
| Ctrl+Mayús+F | Buscar por nombre |
| Ctrl+Mayús+I | Ir al Inbox |
| Ctrl+Alt+I | Poner el texto seleccionado como nombre |
| Ctrl+F | Buscar dentro del documento que ves |
| F3 / Mayús+F3 | Siguiente / anterior coincidencia |
| Ctrl+Alt+W | Mostrar u ocultar Anaquel |
| Ctrl+Alt+N / Ctrl+Alt+P | Capturar texto / pantalla |
| Ctrl+Q | Salir |
| F1 | Abrir este manual |
| F2, F5, Supr, Retroceso | Renombrar, actualizar, eliminar, subir |

Los atajos de mover, copiar, ir y deshacer se pueden cambiar en Configuración › Atajos. La chuleta completa está en el botón del teclado.

## 18. Si algo falla

- **Este manual dentro del programa**: pulsa **F1** o el botón del libro en la barra lateral. Tiene un buscador (Ctrl+F; Intro salta a la siguiente coincidencia, sin importar acentos ni mayúsculas) y el índice de arriba lleva a cada apartado.

- **No encuentra un documento**: comprueba que el índice de esa base está al día (Actualizar todos los índices).
- **Un PDF no se deja modificar**: puede estar firmado o protegido, o abierto en la ventana de anotar.
- **Una tecla no responde**: otro programa puede tener ya esa combinación; cámbiala en Configuración › Atajos.
- **El audio no se transcribe y dice que la biblioteca de C++ es demasiado antigua**: instala el redistribuible actual de Visual C++ de Microsoft (el enlace viene en el mensaje) y vuelve a abrir Anaquel. Los instaladores x64 ya traen la suya; puede pasar en ARM64 o si has compilado Anaquel tú mismo.
- **El móvil dice que la conexión no es segura aunque el certificado esté instalado**: el navegador recuerda un aviso de antes de instalarlo. En Chrome de Android, en el candado de la dirección, borra los datos y permisos del sitio y vuelve a entrar.
- **Algo raro**: abre **Registro** (barra lateral); ahí queda cada acción y cada error.
