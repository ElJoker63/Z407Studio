# Z407 Studio

Control remoto nativo para Windows del sistema de altavoces **Logitech Z407**, reescrito en **C# / WPF (.NET 10)** como reemplazo de la app Flet + Python. Incluye diagnóstico del enlace Bluetooth A2DP y reparación automática de los cortes de audio.

![Z407 Studio](Assets/preview.png?v=2)

## Por qué C# / WPF

- **Un solo ejecutable nativo** para Windows 11: sin Python, sin Flet, sin servidor web ni runtime embebido.
- **Bluetooth LE por WinRT** (`Windows.Devices.Bluetooth`): el mismo protocolo GATT propietario del Z407 (`fdc2` / comandos `80xx` / `81xx`), con reconexión automática y handshake `8405 → 8400`.
- **Core Audio de Windows**: el volumen del PC y la salida predeterminada se leen y escriben de verdad (`IAudioEndpointVolume`, `IPolicyConfig`), no simulando teclas.
- **Diagnóstico del enlace A2DP**: detecta cuándo el perfil Bluetooth Classic se cae, cuenta las caídas, registra la salida a la que Windows saltó y **devuelve la salida al Z407** cuando vuelve.
- **Auto-reparación**: si el altavoz está encendido (BLE responde) pero A2DP lleva caído más de 6 s, reinicia el servicio A2DP del Z407 con `BluetoothSetServiceState` sin desemparejarlo.
- **Interfaz propia**: WPF con estilos personalizados, dial de volumen animado, bandeja del sistema, instancia única y modo de inicio con Windows.

## Características

| Zona | Qué hace |
|---|---|
| **Conexión BLE** | Escanea, conecta, suscribe notificaciones y reconecta automáticamente. Muestra estado, dirección y RSSI. |
| **Volumen del Z407** | Botones − / + por BLE; el nivel mostrado es el **volumen real del altavoz** leído del endpoint A2DP vía AVRCP (32 pasos de hardware), con anillo de progreso. |
| **Transporte del Z407** | Pista anterior, Play/Pausa y pista siguiente por BLE. |
| **Entrada de audio** | Cambio entre Bluetooth, AUX (3.5 mm) y USB, y botón de emparejamiento Bluetooth. |
| **Graves** | Subir / bajar graves por BLE con barra de 16 niveles y calibración **Mín / Máx** para fijar los extremos reales del dial. |
| **Salida del PC** | Nombre de la salida predeterminada, slider de volumen real, mute y botón **Usar Z407**. |
| **Reproductor del PC** | Teclas multimedia anterior / Play-Pausa / siguiente. |
| **Diagnóstico de enlace** | Estado A2DP, salida actual, caídas de hoy, última caída y log de actividad. |
| **Auto-reparación** | Toggles de auto-reparar A2DP y devolver la salida al Z407; botón **REPARAR AUDIO**. |
| **Energía USB** | Muestra y permite activar/desactivar la suspensión selectiva USB del plan de energía (causa conocida de cortes en radios Intel). |
| **Bandeja** | Cerrar guarda en bandeja; doble clic o segunda instancia reabre. Menú con volumen, play/pausa, reparar, inicio con Windows, reset de fábrica y salida. |
| **Registro** | Log visual + archivo diario en `%LOCALAPPDATA%\Z407Studio\logs\` y botón **Copiar diagnóstico**. |

## Uso

### Descargar

El ejecutable se publica en **[Releases](https://github.com/ElJoker63/Z407Studio/releases)**. Cada release incluye `Z407Studio.exe` y su SHA-256.

Requiere **.NET 10 Desktop Runtime** (el .exe es framework-dependent, ~27 MB) y Windows 10 19041+ / Windows 11 x64.

### Desde el código

```powershell
cd E:\_APPS\Z407Control
dotnet run
```

Requisitos: Windows 10 19041+ / Windows 11 x64, .NET 10 SDK o Desktop Runtime, Bluetooth activado y el Z407 emparejado como audio Bluetooth clásico.

### Compilar y publicar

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

También puede lanzarse a mano desde **Actions → Build & Release → Run workflow** (en ese caso solo sube el artefacto, sin release).

## Cómo funciona la reparación

Cuando el Z407 se queda sin audio, casi siempre es el **perfil A2DP** (Bluetooth Classic) el que se cayó o se quedó colgado, aunque el altavoz siga encendido. La app:

1. Vigila cada 500 ms el endpoint de audio `Auriculares (Logi Z407)` vía Core Audio.
2. Si desaparece, registra la caída y a qué salida saltó Windows.
3. Si BLE sigue conectado (el altavoz está encendido) y A2DP no vuelve en 6 s, desactiva y reactiva el servicio A2DP `{0000110b-0000-1000-8000-00805f9b34fb}` del dispositivo clásico `EC8193945B4E` con `BluetoothSetServiceState`.
4. Espera a que el endpoint vuelva, reenvía `8101` (entrada Bluetooth) y fija el Z407 como salida predeterminada si estaba activado.
5. Si hace falta permisos de administrador, el botón manual **REPARAR AUDIO** relanza la misma app con UAC solo para ese paso (`--repair-a2dp <dir>`).

El diagnóstico completo de tu PC y la evidencia recogida están en **[DIAGNOSTICO.md](DIAGNOSTICO.md)**.

## Mapa del proyecto

```
Z407Control/
├─ App.xaml / App.xaml.cs           Instancia única, modo --tray, helper --repair-a2dp, --probe
├─ MainWindow.xaml                  UI WPF (tarjetas, dial, transporte, diagnóstico)
├─ MainWindow.xaml.cs               Estado, polling, auto-reparación, bandeja
├─ Themes/Styles.xaml               Paleta, botones, toggle switches, slider, tipografía
├─ Services/
│  ├─ Z407BleClient.cs              GATT BLE WinRT, escaneo, handshake y comandos
│  ├─ CoreAudioService.cs           Endpoints, volumen real y salida predeterminada
│  ├─ BluetoothAudioRepair.cs       A2DP clásico, interop bthprops, helper elevado
│  ├─ SettingsService.cs            settings.json en %APPDATA%\Z407Studio
│  ├─ ActivityLog.cs                Log visual + archivo diario
│  ├─ StartupService.cs             Inicio con Windows y ajuste de energía USB
│  ├─ MediaKeys.cs                  Teclas multimedia del PC
│  └─ Models.cs                     Modelos y snapshot de audio
├─ Assets/                          Icono, logo y vista previa
├─ DIAGNOSTICO.md                   Informe del problema de audio y evidencias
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

## Notas

- **Volumen real:** el Z407 no responde lecturas absolutas por GATT fdc2, pero expone AVRCP Absolute Volume en Windows. La app lee el volumen real del endpoint A2DP ("Auriculares (Logi Z407)") y lo muestra en vivo (32 pasos de hardware); los comandos BLE `8002`/`8003` mueven ese mismo nivel real.
- **Auto-reparación silenciosa:** la app vigila (1) la desaparición del endpoint A2DP, (2) que Windows no cambie la salida predeterminada a otro dispositivo y (3) el estado del enlace Bluetooth clásico vía WinRT (`BluetoothDevice.ConnectionStatus`). Todo es lectura pasiva: no envía comandos al altavoz ni mueve el volumen, así que no aparece el OSD de volumen en pantalla. Si detecta el fallo con el Z407 encendido (BLE listo), reinicia el perfil A2DP automáticamente con cooldown.
- **Graves:** el Z407 no informa los graves por BLE (solo acks `C000`/`C001`). La barra de 16 niveles es estimada; los botones **Mín / Máx** llevan el dial físico al extremo y fijan el origen/tope de la escala.
- **UI:** tipografías oficiales de Logitech (`BrownPro` / `BrownLogitechPan`, extraídas de G HUB) incrustadas como recursos en `Assets\Fonts`.
- El slider del PC controla la **salida predeterminada actual** de Windows. Si el Z407 no es la salida predeterminada, usa el botón **Usar Z407**.
- No ejecutes la app Flet antigua al mismo tiempo: el servicio BLE remoto del Z407 admite una sola conexión y dos centrales compitiendo pueden provocar reconexiones.
- Primer arranque: la app escanea ~6 s. Si el Z407 está apagado, sigue reintentando en segundo plano sin bloquear la UI.
