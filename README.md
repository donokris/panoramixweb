# Panoramix Web

Reescritura del marcador predictivo Panoramix (VB.NET, `panoramix.vb`) como servicio web para Debian 13.
Un solo servicio maneja varias campañas y sirve la pantalla de control en el navegador.
Predictivo (PHP) se usa tal cual, por sus mismos endpoints.

- **Fase 1:** motor en .NET 10 (cálculo de ritmo, control de crucero, llamadas, AMI, Predictivo).
- **Fase 2:** web en Vue 3 con login, roles, controles, bitácora y tiempo real.

## La web

| Pantalla | Qué hace | Quién |
| --- | --- | --- |
| Campañas | Tarjetas con contestación, disponibles, activas y sin agente de cada campaña, en vivo | Todos (solo sus campañas) |
| Campaña | Lo que era la ventana de Panoramix: iniciar/detener, crucero, overdial, colgador, balanceo de carriers, grabadora, reset, contadores, gráfica de contestación, llamadas y agentes | Ver: todos · Cambiar: Supervisor y Admin |
| Parámetros | Lo que antes eran constantes en `panoramix.vb`: `campaign`, `dialerprefix`, `click2dialprefix`, `asterisknodeid`, `asteriskNodeIP`, `precarga_server`, `centroPrecarga`, `gwSIP`, `cadenaMarcadoTrk`, `cadenaMarcadoTrk2`, `campaniaCtroCosto`, usuario y contraseña AMI, líneas, modo de marcación, etc. Crear y borrar campañas | Ver: Supervisor y Admin · Cambiar: Admin |
| Bitácora | Quién cambió qué y cuándo, incluido cada parámetro (valor anterior → nuevo) | Supervisor y Admin |
| Usuarios | Alta, baja, rol, campañas asignadas, activar/desactivar, cambio de contraseña | Admin |
| Mi cuenta | Cambiar la propia contraseña | Todos |

Roles: **Admin** (todo), **Supervisor** (controla campañas), **Monitor** (solo ve). A un Supervisor o Monitor
se le pueden asignar campañas específicas; sin asignación ve todas.

Seguridad: contraseñas con PBKDF2-SHA256, cookie `HttpOnly` + `SameSite=Strict`, encabezado anti-CSRF en cada cambio,
límite de 10 intentos de login cada 5 minutos por IP, y cambios de rol o desactivación que aplican de inmediato.
Usuarios en `users.json` y bitácora en `audit.jsonl` dentro de `Panoramix:DataDirectory`.

**Primer usuario:** al arrancar sin usuarios, si existe `Panoramix__BootstrapAdminPassword`, se crea `admin` con esa
contraseña (10 caracteres o más, letras y números). Entra, cámbiala en *Mi cuenta* y quita la variable.

## Modo simulación

Para capacitar o probar la web sin marcar a nadie:

```bash
cd src/Panoramix.Engine
ASPNETCORE_ENVIRONMENT=Simulacion Panoramix__BootstrapAdminPassword=Prueba12345 dotnet run
# abrir http://127.0.0.1:5080  (usuario admin)
```

Usa `appsettings.Simulacion.json`: dos campañas con 12 agentes simulados. Asterisk y Predictivo son simulados
(`src/Panoramix.Engine/Simulation`); el motor, el crucero y la web son los reales.

## Estructura

```
src/Panoramix.Core/          Lógica pura, sin red (se puede probar sin Asterisk)
  Configuration/             CampaignOptions: lo que antes eran constantes en panoramix.vb
  Domain/                    Agente, llamada, registro, contadores, LeadParser
  Pacing/PacingCalculator.cs Port de Dialer(): cuántas llamadas lanzar (incluye control de crucero)
  Calls/CallLogic.cs         Port de HandleAsteriskEvent: estados, colgados y hangcodes
  Ami/AmiMessage.cs          Lectura de eventos y armado de comandos AMI
  Predictivo/                Contrato con los PHP de Predictivo
src/Panoramix.Web/           Pantallas en Vue 3 (se compilan a src/Panoramix.Engine/wwwroot)
src/Panoramix.Engine/        Servicio que corre siempre y sirve la web
  Api/Endpoints.cs           API: sesión, controles de campaña, bitácora, usuarios
  Api/ConfigEndpoints.cs     API del módulo de parámetros
  Security/Users.cs          Usuarios, roles y contraseñas
  Services/LiveUpdates.cs    Tiempo real (SignalR) e histórico de la última hora
  Simulation/                Asterisk y Predictivo simulados
  Infrastructure/            Conexión AMI (5038/5039) y cliente HTTP de Predictivo
  Services/CampaignEngine.cs Port de los 7 hilos de DialerEngine para UNA campaña
  Services/EngineHost.cs     Arranca las campañas; CampaignManager las agrega, cambia o quita en caliente
  appsettings.json           Configuración de servidores y campañas
tests/Panoramix.Tests/       Pruebas (reglas, correcciones y una simulación completa)
deploy/panoramix.service     Unidad de systemd para Debian 13
```

Equivalencias con el original:

| panoramix.vb | Aquí |
| --- | --- |
| `Dialer()` | `PacingCalculator.Step` + `CampaignEngine.DialerCycleAsync` |
| `Joiner()` / `joinCallProc` | `CampaignEngine.JoinerCycleAsync` / `JoinFlowAsync` |
| `AvailSeeker` / `SwarnSeeker` | `PreAvailCycleAsync` / `SignedAgentsCycleAsync` |
| `StatusWatchdog` | `WatchdogCycleAsync` |
| `AsteriskEventListener` / `AsteriskCommandSender` | `AmiConnection` |
| `AsteriskCall.ProcOriginateCall` | `CampaignEngine.OriginateFlowAsync` + `CallLogic.BuildOriginate` |
| `AsteriskCall.HandleAsteriskEvent` | `CallLogic.HandleEvent` |

## Compilar y probar

Requiere el SDK de .NET 10 (`apt install dotnet-sdk-10.0` en Debian 13 con el repositorio de Microsoft)
y, solo para modificar las pantallas, Node.js 20 o más nuevo.

```bash
# Pantallas (solo si cambiaste algo en src/Panoramix.Web; el resultado compilado ya viene en wwwroot)
cd src/Panoramix.Web && npm install && npm run build && cd ../..
# Para editar pantallas con recarga instantánea: deja el motor corriendo y en otra terminal `npm run dev`

dotnet build
dotnet run --project tests/Panoramix.Tests          # todas las pruebas
dotnet run --project tests/Panoramix.Tests -- Crucero  # solo las que contienen "Crucero"
```

Las pruebas usan un corredor propio en lugar de xUnit porque el entorno donde se escribió no tenía acceso a NuGet.
Se pueden pasar a xUnit sin cambiar su contenido.

## Configurar

Los parámetros de cada campaña se cambian **desde la web**, en *Parámetros*, sin recompilar. Se guardan en
`campaigns.json` dentro de `Panoramix:DataDirectory` (permisos 600, porque guarda la contraseña AMI).

Reglas del módulo de parámetros:

- Solo un **Admin** cambia parámetros; un Supervisor los ve.
- Se guardan **solo con la campaña detenida y sin llamadas en curso**. Si está marcando, la pantalla lo avisa y
  habilita *Guardar* sola cuando terminan las llamadas.
- Cada campo valida su formato (URLs con `http://`, IP válida, nodo numérico, troncales sin espacios, rangos).
- La contraseña AMI se puede escribir pero nunca se muestra ni se escribe en la bitácora.
- Las URLs de Predictivo se ponen **sin la campaña al final**: se agrega sola con el campo `campaign`.
  La pantalla muestra en vivo cómo quedan `allocatecall.php`, `requestcallid.php`, `pre_avail.php` y los canales.

`src/Panoramix.Engine/appsettings.json` solo se usa **la primera vez** (cuando todavía no existe `campaigns.json`)
para llenar las campañas iniciales. El ejemplo `citisofom` tiene los valores del build *CITI SOFOM SJR2 1.3*.
El usuario y contraseña AMI de esa primera carga pueden venir de variables de entorno:

```bash
Panoramix__AsteriskServers__nodo1030__Username=...
Panoramix__AsteriskServers__nodo1030__Secret=...
```

Después se cambian en *Parámetros → Asterisk*.

Las campañas arrancan **detenidas**; alguien con rol Supervisor o Admin las inicia desde la web.

## Instalar en Debian 13

```bash
dotnet publish src/Panoramix.Engine -c Release -o /opt/panoramix
sudo useradd --system --home /opt/panoramix panoramix
sudo cp deploy/panoramix.service /etc/systemd/system/
sudo install -d -o panoramix /var/lib/panoramix
sudo install -m 600 -o panoramix deploy/panoramix.env.example /etc/panoramix.env   # llenar contraseñas
sudo systemctl daemon-reload && sudo systemctl enable --now panoramix
journalctl -u panoramix -f
```

Para entrar desde otras máquinas, poner nginx con HTTPS delante (`deploy/nginx-panoramix.conf`).
El motor sigue escuchando solo en `127.0.0.1:5080`.

El servidor necesita llegar a Asterisk (5038 y 5039) y a los servidores de Predictivo (172.43.62.113 y 172.43.62.102).

## Errores del original que se corrigieron

Cada uno tiene una prueba con el prefijo `Correccion_` o un comentario `CORRECCION:` en el código.

| # | Error en panoramix.vb / gui.vb | Efecto | Corrección |
| --- | --- | --- | --- |
| 1 | `dropcount / joinedcount` con 0 unidas daba Infinito y `CInt` lanzaba excepción | El hilo del marcador moría sin aviso; seguía "encendido" sin marcar | Sin unidas y con pérdidas = 100 % de pérdida (frena) |
| 2 | Modo amex: `1 / (contestacion / 100)` con contestación 0 | Marcaba sin límite hasta 90 llamadas | Sin contestación, una llamada por agente |
| 3 | `joinedcount / lazyCount` calculado y nunca usado | División entre cero muerta | Se eliminó |
| 4 | Causa de colgado comparada como texto (`"4" >= "31"` era verdadero) | Contador "Cause >= 31" inflado | Comparación numérica |
| 5 | Colgado en CallAck de más de 9 s sumaba a error **y** a no-contestada | Contadores dobles | Se cuenta una sola vez |
| 6 | CallAck de 25 s o más sumaba al contador de menos de 25 s | Contador equivocado | Va a "más de 25 s" |
| 7 | Contestada sin agente: calificaba 60 a los 8 s y otra vez al colgar | Doble calificación en Sicall | Una sola vez |
| 8 | La revisión de 8 s solo corría si llegaba un evento de Asterisk | Llamadas contestadas sin colgar | Se revisa en cada ciclo |
| 9 | El Joiner cambiaba la llamada a Joining dentro del hilo nuevo | Una llamada podía ir a dos agentes | Se marca antes de lanzar la unión |
| 10 | Al pasar a JoinReq no se reiniciaba el reloj del agente | El vigilante lo regresaba a Swarn casi de inmediato | Se reinicia |
| 11 | El vigilante usaba otro semáforo (`sem_avail`) para la misma lista | Condición de carrera | Un solo candado |
| 12 | `setagentstatus` con agente vacío al colgar llamadas sin agente | Registros basura en `emp_status` | Solo si hubo agente |
| 13 | Reintentos con `GoTo` sin espera (allocate, AMI, getswarnagents) | CPU al 100 % y servidores saturados | Espera de 2 a 30 s |
| 14 | Si `requestcallid.php` fallaba, el hilo moría y la llamada quedaba "en proceso" | Frenaba la marcación para siempre | Se limpia la llamada; además limpieza a los 2 min sin respuesta |
| 15 | `MsgBox` desde hilos de fondo al fallar `pre_avail.php` | La aplicación se bloqueaba esperando un clic | Log |
| 16 | `rt1` con `HtmlEncode` y demás parámetros sin codificar | URLs rotas con `#`, `&` o espacios | Todo con codificación de URL |
| 17 | `Dispose` abortaba `AvailSeeker` dos veces y nunca el vigilante; `Thread.Abort` no existe en .NET moderno | Cierre sucio | Cancelación limpia |
| 18 | Parser AMI cortaba valores con `:` | Canales `SIP/ip:puerto` truncados | Se parte solo en el primer `:` |
| 19 | `Action: Logoff` mal formado en la unión | Comando inválido | Conexión compartida, sin logoff por unión |
| 20 | Colgador "20" ponía 22 s | Timbrado distinto al elegido | 20 s |
| 21 | Registro con campos faltantes tronaba con `IndexOutOfRange` | Hilo de la llamada muerto | Campos vacíos |
| 22 | Cada evento AMI se copiaba a todas las llamadas activas | Carga alta con 240 líneas | Índices por CallerID, Uniqueid y canal |
| 23 | Usuario y contraseña AMI en el código | Riesgo de seguridad | Variables de entorno |

Decisión de diseño: en modo normal el original no esperaba después de la 3.ª llamada de cada ciclo
(`If a <> startcalls And a <> 3`), mandando las llamadas 3 y 4 juntas. Aquí la espera es igual entre todas
(`InterDialingDelayMs`): ráfagas así son lo que los comentarios del original culpan de "ringings pegados" con algunos carriers.

## Pendiente

- Probar contra un Asterisk de pruebas antes de cualquier campaña real (Fase 3: piloto en paralelo con el .exe).
- Fuera de este repo, en Predictivo: cambiar las contraseñas que están en `connections/*.php`.
