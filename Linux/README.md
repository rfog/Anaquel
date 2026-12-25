# Anaquel para Linux (prototipo)

Núcleo de Anaquel sin interfaz, `anaquel-core`, que usa el mismo código de índices que la aplicación de Windows.

```
dotnet build
dotnet run --project src/Anaquel.Core.Cli -- help
```

La interfaz de escritorio (Qt 6 y KDE Frameworks 6) está en [shell](shell/README.md), los servicios y atajos en [integration](integration/README.md) y el paquete para Arch en [packaging](packaging/README.md).
