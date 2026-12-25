# Integración con el escritorio (KDE Plasma, systemd de usuario)

Copias de lo instalado en el equipo de desarrollo; las rutas asumen `~/.local/bin` y `~/.local/share/Anaquel/app`.

```
dotnet publish src/Anaquel.Core.Cli/Anaquel.Core.Cli.csproj -c Release -o ~/.local/share/Anaquel/app --no-self-contained
cp anaquel-core anaquel-guardar-seleccion anaquel-captura-region ~/.local/bin/ && chmod +x ~/.local/bin/anaquel-*
cp *.desktop ~/.local/share/applications/
cp anaquel-web.service ~/.config/systemd/user/ && systemctl --user enable --now anaquel-web
anaquel-core web-password
```

- `anaquel-web.service`: interfaz web de solo lectura en `localhost:8787`. Cambiar `--publish` para elegir índices; añadir `--lan` para abrirla a la red (HTTP sin cifrar: solo red local o VPN).
- `anaquel-monitor.service`: mueve al Inbox lo que llegue a la carpeta vigilada (`anaquel-core monitor set-folder CARPETA`) y aplica las reglas marcadas `--auto`; avisa con `notify-send`. Sin carpeta ni reglas no hace nada.
- `anaquel-offline.timer` + `.service`: cada 15 min sincroniza las carpetas de Drive marcadas con `anaquel-core offline add` (nunca hace una primera sincronización por su cuenta). Instalar con `systemctl --user enable --now anaquel-offline.timer`.
- Atajos: Preferencias del sistema › Atajos › Añadir nuevo › Aplicación, y elegir «Anaquel: guardar selección» y «Anaquel: captura de región».
- `~/.local/bin` debe estar en el `PATH` de la sesión: lo usan los lanzadores `.desktop` y `anaquel-core` desde la terminal.
