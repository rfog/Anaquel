# Paquete para Arch

`makepkg -si` en esta carpeta compila el árbol de trabajo (núcleo .NET + interfaz Qt/KF6) y lo instala en `/usr`:
`anaquel` (interfaz), `anaquel-core` (lanzador del núcleo en `/usr/lib/anaquel`) y los servicios de usuario
`anaquel-monitor`, `anaquel-offline` (+ temporizador) y `anaquel-web` en `/usr/lib/systemd/user` (no se activan solos).
`anaquel-web.service` publica los índices que indique su línea `ExecStart`: edítalo (`systemctl --user edit --full anaquel-web`) o usa Configuración › Web.
