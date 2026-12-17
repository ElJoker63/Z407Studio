# Diagnóstico: cortes de audio del Logitech Z407

**Fecha del análisis:** 17 de diciembre de 2026
**Equipo:** `DESKTOP-VL8R19B` — Windows 11 Pro 10.0.26300
**Altavoz:** Logitech Z407, dirección Bluetooth clásica `EC8193945B4E`, A2DP `VID_000103E0 PID_2835`
**Radio:** Intel Wi-Fi 6 AX200; Bluetooth USB `VID_8087&PID_0029`, driver Intel `23.90.0.8` (FW `14.127.1.5`)

---

## Resumen ejecutivo

El problema **no es la interfaz de la app Flet**: el enlace **Bluetooth Classic A2DP** (el que transporta el audio) se está cayendo y reconectando a nivel de Windows/Bluetooth. El endpoint de reproducción del Z407 pasa por `Activo → Desconectado (unplugged) → No presente → Activo` una y otra vez. Cuando eso ocurre, Windows cambia la salida predeterminada a otro dispositivo (en la prueba controlada saltó a *Altavoces (Steam Streaming Speakers)*) y el usuario percibe "silencio" aunque el altavoz siga encendido.

**Principal sospechoso encontrado:** la **suspensión selectiva USB** estaba activada en el plan de energía (`AC = 1`) y el radio Bluetooth Intel es un dispositivo USB con `DeviceSelectiveSuspended = 1`. Windows puede suspender el radio cuando está ocioso, tumbando el perfil A2DP. Ya se desactivó desde Z407 Studio.

**Segundo factor:** cuando A2DP reaparece, Windows no siempre devuelve la salida predeterminada al Z407. La app ahora lo detecta y la devuelve automáticamente.

**Reparación:** Z407 Studio reinicia el servicio A2DP del Z407 sin desemparejarlo (`BluetoothSetServiceState`), reenvía la entrada Bluetooth (`8101`) y fija la salida predeterminada. La prueba controlada funcionó: el audio volvió en 5 segundos y la salida quedó en el Z407.

---

## Evidencia recogida

### 1. El endpoint A2DP se cae y reconecta repetidamente

En el log `Microsoft-Windows-Audio/Operational`, el endpoint `Auriculares (2- Logi Z407)` (`{0.0.0.00000000}.{c4005029-7dd6-4bb4-960a-4a2c2c407c43}`) muestra transiciones de estado (`1 = activo`, `4 = no presente`, `8 = desconectado`) del tipo:

```
... 8 (unplugged) → 4 (not present) → 8 → 1 (active) ...
```

Ejemplos reales del registro retenido:

| Fecha/hora | Transición | Interpretación |
|---|---|---|
| 11 dic 22:24:07 → 22:24:12 | 8 → 4 → 8 → 1 | Caída y reconexión completa de A2DP en 5 s |
| 13 dic 22:26:37 → 22:26:45 | 8 → 4 → 8 → 1 | Caída y reconexión en 8 s |
| 15 dic 19:44:04 → 19:44:09 | 8 → 4 → 8 → 1 | Caída y reconexión en 5 s |
| 16 dic 21:29:27 → 21:29:33 | 8 → 1 | Caída y reconexión en 6 s |
| 16 dic 23:04:11 → 23:04:23 | 8 → 4 → 8 → 1 | Re-enumeración completa tras arranque/reinicio del stack |
| 16 dic 23:57:39 → 23:57:41 | 8 → 1 | Re-enumeración de todos los endpoints (reanudación del sistema) |

No es un corte de una app concreta: es el perfil de audio Bluetooth el que desaparece y vuelve.

### 2. El contador de conexiones A2DP es altísimo

La clave del dispositivo A2DP del Z407 en el registro de Windows:

```
HKLM\SYSTEM\CurrentControlSet\Enum\BTHENUM\{0000110b-...}_VID&000103e0_PID&2835\
  8&1e573001&0&ec8193945b4e_c00000000\Device Parameters\ConnectionCount
```

tenía **354** conexiones acumuladas en el momento del diagnóstico. Tras la prueba controlada de reparación subió a **358**, confirmando que cada ciclo desactiva/reactiva el perfil y Windows vuelve a conectar el endpoint.

### 3. Prueba controlada de reparación (17 dic 2026, 00:17:38)

Se ejecutó el mismo mecanismo que usa el botón **REPARAR AUDIO** (desactivar A2DP 1.3 s y reactivarlo):

```
00:17:38  [AVISO] Enlace A2DP perdido. Windows cambió la salida a: Altavoces (Steam Streaming Speakers)
00:17:39  [INFO]  Perfil A2DP reconectado por Windows (conexión #358)
00:17:43  [OK]    Enlace A2DP restaurado tras 5 s
```

Resultado: el endpoint `Auriculares (Logi Z407)` volvió a estado activo y terminó como **salida predeterminada** (`Z407IsDefault = True`). La reparación no requiere desemparejar ni volver a emparejar el altavoz; en esta máquina funcionó sin elevación (el helper `--repair-a2dp` devolvió código 0).

### 4. Energía: suspensión selectiva USB activada

- `powercfg` mostraba la configuración **Suspensión selectiva de USB = Habilitado (1)** en corriente alterna para el plan *Equilibrado*.
- El radio Bluetooth Intel (`USB\VID_8087&PID_0029\6&3af0f9ce&0&12`) tenía `DeviceSelectiveSuspended = 1`.
- El perfil de energía USB es un mecanismo típico por el que un radio Bluetooth USB deja de responder tras un periodo de inactividad y se pierde A2DP.
- Desde la tarjeta **ENERGÍA DEL RADIO BLUETOOTH** de Z407 Studio se desactivó la suspensión selectiva USB en AC. El estado actual es **desactivada**.

### 5. Entorno Bluetooth

- **Wi-Fi:** Intel Wi-Fi 6 AX200 con el radio de software **desactivado** en el momento del análisis → no hay coexistencia 2,4 GHz Wi-Fi/BT causando el problema ahora. Si más adelante se activa Wi-Fi en 2,4 GHz, podría contribuir a microcortes; preferir 5 GHz.
- **Otros dispositivos de audio Bluetooth emparejados:** JBL TUNE660NC, Baseus Bass BP1 NC, soundcore P25i y DualSense. No están conectados como salida activa, pero Windows puede reconectarlos o competir por el adaptador; el Z407 solo admite una fuente Bluetooth de audio a la vez.
- **Evento BTHUSB 18:** Windows avisa de que no puede guardar claves de enlace en el adaptador local (afecta a teclados BT en el arranque/BIOS, no al audio).
- **Reanudación:** al volver de suspensión, Windows re-enumera todos los endpoints de audio; A2DP puede tardar o no recuperar el stream. La app cubre este caso con la auto-reparación.

### 6. La app Flet no era la causa raíz

El código original (`main.py`) usaba `bleak` para el servicio GATT remoto del Z407 y `pyautogui` para teclas del PC. El servicio GATT (`fdc2`) es independiente del perfil A2DP clásico. La app Flet podía contribuir indirectamente (una conexión BLE extra, o el bucle de escaneo cada 5 s si se perdía la conexión), pero los eventos de caída de A2DP están en el stack de audio de Windows. Aun así, se recomienda **no ejecutar ambas apps a la vez**: el Z407 solo admite una conexión BLE remota y dos clientes compitiendo pueden desconectarse mutuamente.

---

## Por qué "desconectar y volver a conectar" en Bluetooth lo arregla

Al apagar/encender Bluetooth o desconectar/reconectar el altavoz, Windows:

1. Rompe y vuelve a crear el perfil A2DP y su endpoint de audio.
2. Reinicia el stream A2DP y el estado de la entrada Bluetooth.
3. Vuelve a seleccionar la salida, a veces restaurando el Z407 como predeterminado.

Z407 Studio hace exactamente eso, pero de forma selectiva y sin tocar el emparejamiento: **solo reinicia el servicio A2DP del Z407** y luego reenvía `8101` (entrada Bluetooth).

---

## Qué hace Z407 Studio para evitarlo

- **Monitor A2DP** cada 500 ms: detecta `activo → caído` y `caído → activo`, cuenta caídas diarias, guarda hora de la última y la salida a la que saltó Windows.
- **Auto-reparación**: si A2DP lleva ≥ 6 s caído, BLE sigue conectado (altavoz encendido) y hay cuota/cooldown, reinicia el perfil A2DP automáticamente (máx. 3 intentos por caída, cooldown 35 s).
- **Restaurar salida**: si el Z407 era la salida predeterminada antes de la caída, al volver lo vuelve a fijar como predeterminado (`IPolicyConfig`: eConsole + eMultimedia).
- **Botón REPARAR AUDIO**: reparación manual inmediata; si Windows pide administrador, eleva solo el helper `--repair-a2dp`.
- **Ajuste de energía USB**: botón para desactivar/reactivar la suspensión selectiva USB en AC.
- **Instancia única**: evita dos conexiones BLE simultáneas.
- **Log y copia de diagnóstico**: registro visual, archivo diario y botón para copiar todo al portapapeles.

---

## Recomendaciones adicionales

1. **No reactives la suspensión selectiva USB** si los cortes desaparecen con ella desactivada. Solo afecta ahorro de energía en un equipo de escritorio.
2. En **Administrador de dispositivos → Bluetooth → Intel(R) Wireless Bluetooth → Administración de energía**, desmarca también *"Permitir que el equipo apague este dispositivo para ahorrar energía"* si quieres doble protección (requiere permisos de administrador; es opcional porque la suspensión selectiva USB ya está desactivada).
3. Si vuelven los cortes, revisa **Caídas hoy** y **Última caída** en la app y pulsa **Copiar diagnóstico**. Si `ConnectionCount` sube sin que la app lo provoque, es el stack Bluetooth/altavoz reconectando por su cuenta.
4. Prueba a **desactivar "Conectar automáticamente"** o quitar el emparejamiento de los auriculares Bluetooth que no uses (JBL, Baseus, soundcore, DualSense). Windows a veces intenta reconectarlos y el Z407 compite por el radio.
5. Mantén actualizado el **driver Intel Bluetooth** (actualmente `23.90.0.8`); si los cortes siguen con USB selectivo desactivado, probar una versión más reciente o la del fabricante del equipo es el siguiente paso lógico.
6. Si el Z407 se queda en silencio tras mucho rato sin reproducir nada, puede ser su **standby** normal: envía Play/Pausa o pulsa **REPARAR AUDIO** (reenvía la entrada Bluetooth).
7. El Z407 no expone volumen/graves reales por BLE; si ajustas desde el mando físico, el valor estimado de la app no se actualiza. Eso es limitación del firmware, no un fallo de la app.

---

## Cómo saber si la causa era la energía USB

- La app ya registra cada caída y reconexión en `%LOCALAPPDATA%\Z407Studio\logs\AAAA-MM-DD.log`.
- Si durante varios días de uso normal **no aparecen líneas `Enlace A2DP perdido`** (o son mucho menos frecuentes) con la suspensión selectiva USB desactivada, la causa principal era el ahorro de energía del radio Intel.
- Si siguen apareciendo caídas con USB desactivado y BLE conectado, la auto-reparación las corrige en segundos, pero conviene revisar driver Bluetooth, horario de apagado automático del altavoz y posibles interferencias/emparejamientos de otros dispositivos.
