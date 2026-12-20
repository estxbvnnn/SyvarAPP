# Syvar RCON

Panel de escritorio para administrar servidores de Rust por WebRCON.

## Descargar y abrir

1. Pulsa **Code → Download ZIP** y descomprime el archivo.
2. Abre **Syvar RCON.exe**. No necesita instalación.
3. Pega tu clave de licencia (pídela al administrador).
4. En **Configuración**, pon la IP, el puerto RCON y la contraseña RCON de tu servidor.

El servidor de Rust debe tener el WebRCON activado (`+rcon.web 1`).

## Si no abre

La app usa **Microsoft Edge WebView2**. Windows 11 y la mayoría de Windows 10 ya lo traen.
Si no se abre ninguna ventana, ejecuta `Requisitos/MicrosoftEdgeWebview2Setup.exe`
(instalador oficial de Microsoft) y vuelve a abrir la app.

El ejecutable no está firmado, así que Windows puede mostrar un aviso la primera vez.

## Complemento para el servidor (opcional)

`Complementos para el servidor/SyvarManager.cs` es un plugin para Oxide/Carbon. Añade a la app
el mapa en vivo, la edición de configuraciones de plugins, el rendimiento por jugador y el
silencio de chat. La consola, el chat, los jugadores y los baneos funcionan sin él.

Para instalarlo, copia el archivo en `oxide/plugins` (o `carbon/plugins`) de tu servidor.

## Requisitos

- Windows 10 u 11 de 64 bits.
- Conexión a internet para activar la licencia.
- La clave queda ligada al primer equipo donde se activa.

## Autor

[estxbvnnn](https://github.com/estxbvnnn)
