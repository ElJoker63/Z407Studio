# Z407 Studio

Aplicación de escritorio nativa para Windows que controla el sistema de altavoces **Logitech Z407** por Bluetooth LE, muestra su **volumen real** (32 pasos de hardware vía AVRCP), cambia su entrada de audio, muestra la **multimedia que suena en Windows** (SMTC), mantiene viva la salida Bluetooth Classic (A2DP) con auto-reparación silenciosa de los cortes y se **actualiza sola desde GitHub Releases**.

Construida desde cero en **C# / WPF (.NET 10)** como un único ejecutable para Windows 10/11 x64.

![Z407 Studio](Assets/preview.png?v=8)

## Características

| Zona | Qué hace |
|---|---|
| **Conexión BLE** | Escanea, conecta, suscribe notificaciones y reconecta automáticamente. Muestra estado, dirección y RSSI. |
| **Volumen del Z407** | Botones − / + por BLE; el nivel mostrado es el **volumen real del altavoz** leído del endpoint A2DP vía AVRCP (32 pasos de hardware), con anillo de progreso. |
| **Transporte del Z407** | Pista anterior, Play/Pausa y pista siguiente por BLE. |
| **Entrada de audio** | Cambio entre Bluetooth, AUX (3.5 mm) y USB, y botón de emparejamiento Bluetooth. |
| **Graves** | Subir / bajar graves por BLE con barra de 16 niveles y calibración **Mín / Máx** para fijar los extremos reales del dial. |
| **Salida del PC** | Nombre de la salida predeterminada, slider de volumen real, mute y botón **Usar Z407**. |
| **Multimedia del PC** | Detecta la sesión multimedia activa de Windows (SMTC), la misma que alimenta la notificación de multimedia: título, artista, app y estado, con play/pausa/anterior/siguiente reales. |
| **Visualizador real** | Captura el audio que está sonando en la salida predeterminada (WASAPI loopback) y calcula un espectro FFT de 12 bandas. Las barras bailan con la canción; el subwoofer, los satélites y el icono del dial se mueven según graves, medios y energía. |
| **Diagnóstico de enlace** | Estado A2DP, salida actual, caídas de hoy, última caída y log de actividad. |
| **Auto-reparación** | Toggles de auto-reparar A2DP y devolver la salida al Z407; botón **REPARAR AUDIO**. Al primer audio tras 10 min de silencio reafirma la entrada Bluetooth del altavoz; al volver de suspensión también reafirma la entrada. |
| **Energía Bluetooth** | Muestra y permite activar/desactivar el ahorro de energía del radio Bluetooth (causa conocida de microcortes en auriculares A2DP como los JBL). Al pulsar pide UAC solo para ese cambio. |
| **Energía USB** | Muestra y permite activar/desactivar la suspensión selectiva USB del plan de energía (otra causa conocida de cortes en radios Intel). |
| **Bandeja** | Cerrar guarda en bandeja; doble clic o segunda instancia reabre. Menú con volumen, play/pausa, reparar, inicio con Windows, buscar actualizaciones, reset de fábrica y salida. |
| **Actualizaciones** | Comprueba GitHub Releases al arrancar y cada 12 h. Si hay versión nueva muestra un aviso para **actualizar ahora** o **aplazar** 12 h; si está en la bandeja avisa con una notificación y deja la entrada «Actualización vX disponible…» en el menú. La descarga verifica el SHA-256 y reemplaza el `.exe` reiniciándose sola. |
| **Registro** | Log visual + archivo diario en `%LOCALAPPDATA%\Z407Studio\logs\` y botón **Copiar diagnóstico**. |

## Descargar

El ejecutable se publica en **[Releases](https://github.com/ElJoker63/Z407Studio/releases)**. Cada release incluye `Z407Studio.exe` y su SHA-256.

Requisitos:

- Windows 10 19041+ o Windows 11 x64.
- **.NET 10 Desktop Runtime** (el `.exe` es framework-dependent, ~27 MB).
- Bluetooth activado y el Z407 emparejado con Windows como **audio Bluetooth clásico (A2DP)**.
- La app no necesita permisos de administrador para funcionar; solo los pide puntualmente si hay que reiniciar el perfil A2DP desde el botón **REPARAR AUDIO** o cambiar el ahorro de energía del radio Bluetooth.

Primer arranque: escanea ~6 s buscando el altavoz. Si el Z407 está apagado, sigue reintentando en segundo plano sin bloquear la interfaz.

## Compilar desde el código

```powershell
git clone https://github.com/ElJoker63/Z407Studio.git
cd Z407Studio
dotnet run
```

Requisitos: Windows 10 19041+ / Windows 11 x64 y **.NET 10 SDK**.

### Publicar

```powershell
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -o dist
```

### Releases automáticas

El workflow [`.github/workflows/release.yml`](.github/workflows/release.yml) compila y publica el `.exe` en GitHub Releases al subir un tag `v*`:

```powershell
git tag v1.0.0
git push origin v1.0.0
```

También puede lanzarse a mano desde **Actions → Build & Release → Run workflow** (en ese caso solo sube el artefacto, sin crear release).

## Cómo funciona la auto-reparación

Cuando el Z407 se queda sin audio, casi siempre es el **perfil A2DP** (Bluetooth Classic) el que se cayó o se quedó mudo, aunque el altavoz siga encendido. La app vigila el enlace cada 500 ms con lecturas pasivas y cubre tres casos:

1. **Desaparición del endpoint A2DP** (`Auriculares (Logi Z407)`): si lleva caído más de 6 s mientras el BLE sigue listo (altavoz encendido), desactiva y reactiva el servicio A2DP `{0000110b-0000-1000-8000-00805f9b34fb}` del dispositivo clásico `EC8193945B4E` con `BluetoothSetServiceState`, sin desemparejar. Al volver, reenvía `8101` (entrada Bluetooth) y devuelve la salida predeterminada al Z407.
2. **Desvío de la salida predeterminada**: si el Z407 sigue activo pero Windows cambió la salida a otro dispositivo, la devuelve automáticamente al Z407 en ~1,5 s.
3. **Enlace Bluetooth clásico caído con endpoint activo**: consulta el estado del enlace clásico vía WinRT (`BluetoothDevice.ConnectionStatus`); si está caído más de 3 s con el endpoint aún "activo" y el BLE respondiendo, reinicia el perfil A2DP.

Toda la vigilancia es lectura pasiva: no envía comandos al altavoz ni mueve el volumen, así que nunca aparece el OSD de volumen de Windows. La auto-reparación tiene cooldown de 35 s y un máximo de 3 intentos por caída para evitar bucles. El botón manual **REPARAR AUDIO** ejecuta el mismo ciclo y, si hace falta, se relanza con UAC solo para ese paso (`--repair-a2dp <dir>`).

Además cubre el caso de **enlace sano pero altavoz mudo**, que Windows no puede detectar: al primer sonido después de ≥10 minutos de silencio reafirma la entrada Bluetooth por BLE (`8101`); y al volver de una suspensión vuelve a reafirmar la entrada Bluetooth. Si el altavoz estaba en AUX/USB o su amplificador dormido, esto lo devuelve al audio sin tocar el volumen ni el emparejamiento.

El informe de diagnóstico del corte de audio y las pruebas realizadas están en **[DIAGNOSTICO.md](DIAGNOSTICO.md)**.

## Herramientas de diagnóstico

| Argumento | Qué hace |
|---|---|
| `--probe` | Sondea BLE, A2DP y Core Audio y escribe el resultado en `probe.log`. |
| `--gatt` | Enumera servicios y características GATT del Z407 en `gatt.log`. |
| `--audio` | Instantánea de endpoints, volumen real, estado en registro, ahorro de energía del radio Bluetooth y pico de audio (`audio.log`). |
| `--avrcp` | Prueba experimental de lectura/escritura del volumen real por AVRCP. |
| `--classic` | Estado del dispositivo Bluetooth clásico vía WinRT (`classic.log`). |
| `--media` | Lista las sesiones multimedia de Windows (SMTC) con título, artista, app y estado (`media.log`). |
| `--spectrum` | Comprueba la captura loopback y los niveles del espectro de 12 bandas durante ~2 s (`spectrum.log`). |
| `--update-check` | Consulta la última release de GitHub, la compara con la versión actual y escribe el resultado en `update.log`. |
| `--set-default <nombre>` | Fija como salida predeterminada la primera salida activa cuyo nombre contenga el texto. |

## Mapa del proyecto

```
Z407Control/
├─ App.xaml / App.xaml.cs           Instancia única, modo --tray, argumentos de diagnóstico y helper --repair-a2dp
├─ MainWindow.xaml                  UI WPF (panel de dispositivo, volumen, graves, salida, actividad)
├─ MainWindow.xaml.cs               Estado, polling, animaciones, auto-reparación, bandeja y actualizaciones
├─ UpdateDialog.xaml / .xaml.cs     Aviso de nueva versión: notas, progreso, actualizar ahora o aplazar
├─ Themes/Styles.xaml               Paleta, plantillas de botones, toggle switches, slider y tipografía
├─ Services/
│  ├─ Z407BleClient.cs              GATT BLE WinRT: escaneo, handshake y comandos
│  ├─ CoreAudioService.cs           Endpoints, volumen real del Z407, salida predeterminada y pico de audio
│  ├─ BluetoothAudioRepair.cs       A2DP clásico, interop bthprops, helper elevado
│  ├─ ClassicLinkMonitor.cs         Estado pasivo del enlace Bluetooth clásico vía WinRT
│  ├─ MediaSessionService.cs        Sesión multimedia de Windows (SMTC): metadatos y controles
│  ├─ AudioSpectrumService.cs       Captura WASAPI loopback + FFT de 12 bandas para el visualizador
│  ├─ UpdateService.cs              GitHub Releases, descarga con SHA-256 y auto-reemplazo del .exe
│  ├─ SettingsService.cs            settings.json en %APPDATA%\Z407Studio
│  ├─ ActivityLog.cs                Log visual + archivo diario
│  ├─ StartupService.cs             Inicio con Windows y PowerTweaks (suspensión selectiva USB)
│  ├─ BluetoothRadioPower.cs        Ahorro de energía del radio Bluetooth (WMI + helper elevado)
│  ├─ MediaKeys.cs                  Teclas multimedia del PC
│  ├─ Models.cs                     Modelos y snapshot de audio
│  ├─ AudioProbe.cs                 Diagnóstico --audio
│  ├─ AvrcpProbe.cs                 Diagnóstico --avrcp
│  └─ GattProbe.cs                  Diagnóstico --gatt
├─ Assets/                          Icono, logo, fuentes y vista previa
├─ DIAGNOSTICO.md                   Informe del problema de audio y evidencias
├─ .github/workflows/release.yml    CI: compila y publica el .exe en Releases
└─ Z407Control.csproj
```

## Comandos BLE del Z407

| Comando | Hex | Acción |
|---|---|---|
| Handshake | `8405` → `8400` | Inicializa el control remoto; respuestas `D4 05 01` y `D4 00 01` |
| Graves + / − | `8000` / `8001` | Ajuste de graves |
| Volumen + / − | `8002` / `8003` | Ajuste de volumen |
| Play / Pausa | `8004` | Transporte del altavoz |
| Siguiente / Anterior | `8005` / `8006` | Transporte del altavoz |
| Entrada Bluetooth | `8101` | Cambia a Bluetooth |
| Entrada AUX | `8102` | Cambia a línea 3.5 mm |
| Entrada USB | `8103` | Cambia a USB (si el firmware lo admite) |
| Emparejar | `8200` | Modo de emparejamiento |
| Reset de fábrica | `8300` | Solo desde la bandeja, con confirmación |

Servicio GATT: `0000fdc2-0000-1000-8000-00805f9b34fb`
Comando: `c2e758b9-0e78-41e0-b0cb-98a593193fc5`
Respuesta: `b84ac9c6-29c5-46d4-bba1-9d534784330f`

## Notas técnicas

- **Volumen real:** el Z407 no responde lecturas absolutas por GATT fdc2, pero expone AVRCP Absolute Volume en Windows. La app lee el volumen real del endpoint A2DP (`Auriculares (Logi Z407)`) y lo muestra en vivo (32 pasos de hardware); los comandos BLE `8002`/`8003` mueven ese mismo nivel real. Por eso no se usan como sonda de enlace: cualquier cambio de volumen dispara el OSD de Windows.
- **Graves:** el Z407 no informa los graves por BLE (solo acks `C000`/`C001`). La barra de 16 niveles es estimada; los botones **Mín / Máx** llevan el dial físico al extremo y fijan el origen/tope de la escala.
- **Multimedia:** la app usa `GlobalSystemMediaTransportControlsSessionManager` (SMTC), la misma fuente que la notificación de multimedia de Windows. Muestra la sesión activa y controla el reproductor sin simular teclas; si no hay sesión, cae a las teclas multimedia clásicas.
- **Visualizador:** NAudio 3.4 (`WasapiRecorderBuilder.WithLoopbackCapture()`) captura el mix de la salida predeterminada de Windows; se analiza con FFT de 2048 muestras y ventana Hann en 12 bandas logarítmicas (42 Hz–14 kHz), con ataque rápido y caída exponencial. No guarda audio a disco. Si cambia la salida predeterminada, la captura se reinicia sola. Las barras muestran el espectro; el cono del subwoofer sigue los graves, los satélites medios/agudos y el icono del dial la energía total.
- **Actualizaciones:** al arrancar y cada 12 h consulta `https://api.github.com/repos/ElJoker63/Z407Studio/releases/latest`. Si el tag `vX.Y.Z` es mayor que la versión del ensamblado, muestra el aviso (o notificación en bandeja si la ventana está oculta), descarga `Z407Studio.exe` a `%LOCALAPPDATA%\Z407Studio\updates\`, compara su SHA-256 con el asset `.sha256` de la release y lanza un script oculto de PowerShell que espera a que la app cierre, sustituye el `.exe` y la vuelve a abrir. «Más tarde» guarda `PostponedUpdateTag` / `PostponedUpdateUntilUtc` y no vuelve a avisar hasta 12 h después (o hasta que se pulse «Buscar actualizaciones»). Si la carpeta de la app no permite escritura, el diálogo lo indica y ofrece abrir la release en GitHub.
- **Ahorro de energía Bluetooth:** se lee y escribe por WMI (`root\wmi:MSPower_DeviceEnable`) sobre el radio Bluetooth físico (USB/PCI). Si está activado, Windows puede suspender el radio para ahorrar energía y aparecen microcortes en auriculares A2DP (como los JBL TUNE660NC) o caídas del Z407; por eso la app muestra su estado y permite desactivarlo. El cambio se aplica con el helper elevado `--bt-radio-power 0|1` y sobrevive reinicios. El estado aparece también en `--audio` (`BluetoothRadioPowerSaving`).
- **El slider del PC** controla el volumen de la **salida predeterminada actual** de Windows. Si el Z407 no es la salida predeterminada, usa el botón **Usar Z407**.
- **Una sola conexión BLE:** el servicio GATT `fdc2` del Z407 admite un único central conectado; no lo controles a la vez desde dos instancias o dos apps.
- **Interfaz:** tipografías oficiales de Logitech (`BrownPro` / `BrownLogitechPan`) incrustadas como recursos en `Assets\Fonts`, paleta oscura con acento cian, animaciones de intro, volumen, barras de graves y LEDs.
- **Ajustes:** se guardan en `%APPDATA%\Z407Studio\settings.json` (volumen, graves, última entrada, toggles de auto-reparación, inicio con Windows).
