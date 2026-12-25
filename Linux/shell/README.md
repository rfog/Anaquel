# Anaquel para KDE (interfaz nativa)

Aplicación **Qt 6 Widgets + KDE Frameworks 6 (C++)** sobre `anaquel-core` (el núcleo .NET de `../src`). No lee índices ni ficheros de
configuración: todo lo pide al núcleo con `anaquel-core … --json`, así que Windows y Linux comparten comportamiento.

- Se eligió **Widgets y no QML** porque la vista de ficheros (`KDirOperator`, la de Dolphin y los diálogos de abrir/guardar) y el visor
  (**Okular como KPart**) son componentes de widgets.
- Panel izquierdo: Inbox, favoritos y bases (las carpetas se leen al abrir cada rama: una base puede ser un disco de nube montado).
  Centro: `KDirOperator` (miniaturas, orden, menú contextual, arrastrar y soltar) o los resultados de la búsqueda. Derecha: vista previa
  (Okular para PDF, DjVu y EPUB; Qt para imágenes, texto, Markdown y HTML; el texto del extractor del núcleo para lo demás).

## Compilar e instalar

Necesita `cmake`, `ninja`, Qt 6 y los frameworks KIO, KParts, KXmlGui, KCoreAddons y KI18n (más `okular` para la vista previa de PDF).

```
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build build
cmake --install build --prefix ~/.local      # binario + lanzador en el menú
```

El núcleo se busca en `ANAQUEL_CORE`, luego en el `PATH` y por último en `~/.local/bin/anaquel-core`.

## Probar sin pantalla

```
QT_QPA_PLATFORM=offscreen ./build/anaquel --folder RUTA --query "texto" --grab captura.png --grab-delay 8000
```

`--preview FICHERO` previsualiza un fichero al abrir. Con `XDG_CONFIG_HOME` propio se evita restaurar la geometría guardada.
