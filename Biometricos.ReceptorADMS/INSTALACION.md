# Receptor ADMS (TA Push) – Instalación en IIS

API que recibe por HTTP las peticiones del biométrico **ZKTeco SenseFace 3A** en modo **TA Push (ADMS)**.

**Fase 2:** registra en un log todo lo que envía el aparato y guarda las checadas en `reporte1`, igual que el Poleo (mismos valores de `actividad`, `mensaje` y `num_transac`), sin duplicar. Solo responde OK al aparato si las checadas quedaron guardadas; si no, el aparato las conserva y las reenvía.

---

## 1. Requisitos

- IIS instalado, con el módulo de ASP.NET Core (`AspNetCoreModuleV2`, lo instala cualquier Hosting Bundle).
- **.NET 8**, de una de dos formas:
  - **Publicación autocontenida** (recomendada en servidores con otros sitios): .NET 8 va dentro de la carpeta del sitio y no se instala nada. Ver sección 3.
  - **ASP.NET Core 8 Hosting Bundle** (gratuito, de Microsoft). Después de instalarlo hay que ejecutar `iisreset`, que reinicia **todos** los sitios del servidor.
- **Microsoft Visual C++ 2013 Redistributable (x64)** (`vcredist_x64.exe`, gratuito). Lo necesita el driver de IBM; sin él la conexión falla con `SQL0902 ... AESEncryptADONET` (ver sección 9). No reinicia IIS.
- Para compilar (solo en la PC de desarrollo): SDK de .NET 8 o superior. El receptor accede a la BD con el Manager (`TSJBC.ManagerI`), igual que Gestión Judicial: sus DLL compiladas están en **`Biometricos.ReceptorADMS\lib`** (vienen en el repositorio y se publican solas). Su código fuente está en `C:\1) PROYECTOS\managerCore` (ver su `LEEME.md`); solo hace falta si se cambia el Manager: compilarlo en Release y volver a copiar `TSJBC.ManagerI.dll` y `TSJBC.CapaDatosI.dll` a `lib`.
- Cada lote de checadas se guarda en **una transacción** del Manager: si algo falla se deshace completo y el aparato lo reenvía; las que ya existían se cuentan como duplicadas.

> **Servidor de pruebas:** el receptor se instaló en **192.9.7.23** solo para simular el servidor real (al final irá en otro). Quedó así: sitio `ReceptorADMS` en `D:\Sitios\ReceptorADMS`, puerto **8081**, publicación autocontenida, BD de **desarrollo** (9089). Ese servidor solo tenía .NET Core 3.1 y además tiene instalado *IBM Data Server Client 11.1*; no estorba, el receptor usa su propio driver (`clidriver` 12.1).

## 2. Configuración (`appsettings.json`)

| Clave | Descripción | Valor por defecto |
|---|---|---|
| `Receptor:Puerto` | Puerto **solo** cuando corre en consola/Visual Studio. En IIS lo define el sitio | `8081` |
| `Receptor:HabilitarSwagger` | Página de documentación y pruebas en `/swagger` | `true` |
| `Receptor:CarpetaLog` | Carpeta del log (relativa a la carpeta del sitio o absoluta) | `Logs` |
| `Receptor:MaxBytesBody` | Máximo de bytes del body que se escriben por petición | `65536` |
| `Receptor:OpcionesSaludo` | Líneas que se mandan al aparato en el saludo inicial. **`TimeZone=-8` es obligatorio**: el aparato toma la hora del servidor y sin esto se adelanta 2 horas | ver archivo |
| `Receptor:IpsPermitidas` | IPs extra que pueden enviar datos (pruebas o aparatos fuera de la BD). Si está vacío e `IpsDesdeBD` = `false`, cualquiera. El mismo equipo siempre puede | `[]` |
| `Receptor:IpsDesdeBD` | Acepta también las IPs de los aparatos PUSH activos (`status` A, Serie PUSH capturada) en `config_biometricosn`. Así basta con registrar el SenseFace en Terminales, sin editar este archivo ni reiniciar | `true` |
| `Receptor:MinutosIpsDesdeBD` | Cada cuántos minutos se relee esa lista. Una IP desconocida se revisa en la BD al momento (máximo una vez cada 30 s) | `5` |
| `Receptor:SwaggerSoloLocal` | Swagger y `/api/bd/prueba` solo desde el mismo equipo | `true` |
| `Receptor:MaxBytesPeticion` | Tamaño máximo de una petición | `10485760` (10 MB) |
| `Receptor:GuardarChecadas` | `true` = guarda en `reporte1`; `false` = solo log | `true` |
| `Receptor:ValidarIpAparato` | Rechaza si la IP no coincide con `ip_biometrico` del aparato | `true` |
| `Receptor:ToleranciaFuturoMin` | Checadas con hora mayor a *ahora + N minutos* se descartan (reloj del aparato mal) | `10` |
| `Receptor:IpsApp` | IPs de las PCs con la app de biométricos que pueden dar de alta o borrar usuarios en los aparatos (`/api/aparatos`). El mismo equipo siempre puede | `["192.9.52.71"]` (PC de desarrollo de TI) |
| `Receptor:MaxComandosPorPeticion` | Comandos que se entregan al aparato en cada consulta | `10` |

`IpsPermitidas` e `IpsApp` se aplican **al guardar el archivo, sin reiniciar** (el cambio aparece en el log: "IPs actualizadas"). Si el JSON queda mal escrito, el receptor conserva las IPs anteriores. El resto de las opciones sí requiere reiniciar el sitio.

Se genera un archivo por día: `Logs\trafico_AAAAMMDD.log`. El estado de cada aparato (última conexión, checadas, último error) queda en `Logs\estado.json` y se consulta en `GET /api/estado`. Los comandos enviados a los aparatos (alta/baja de usuarios) quedan en `Logs\comandos.json` y los usuarios que reporta cada aparato en `Logs\usuarios.json` (sin plantillas de huella ni rostro).

### Conexión a la base de datos (`conexion.json`)

La cadena de conexión va en un archivo aparte que **no se sube a Git**. Copiar `conexion.ejemplo.json` como `conexion.json` junto al ejecutable y poner la cadena real (la misma de `ibmconex` en la aplicación de biométricos). Para pruebas debe apuntar a **desarrollo (puerto 9089)**.

Para comprobarla, desde el mismo equipo: `http://localhost:8081/api/bd/prueba` (solo lectura).

### Registrar un aparato PUSH

El receptor identifica al aparato por su número de serie en `config_biometricosn.num_serie`. Se registra desde la app de Biométricos, en **Terminales**, campo **Serie PUSH** (vacío = aparato tradicional con zkemkeeper). También se puede con `Scripts\01_registrar_senseface_desarrollo.sql`. Si el SN no está registrado, el receptor responde `ERROR` y el aparato conserva sus checadas hasta que se registre.

En la app, los aparatos con serie PUSH no se conectan por el puerto 4370: Poleo y Sincronizar los omiten, Consulta muestra sus checadas desde la BD, y Usuarios/Transferencia avisan que no aplica. Para ver el estado del aparato en Terminales, el `App.config` de la app debe tener `<add key="ReceptorADMS" value="http://SERVIDOR:8081" />` en `appSettings`.

> **Nota sobre `ATTLOGStamp=None`:** el aparato puede enviar todo su historial. En esta fase eso sirve para capturar el formato real. El aparato considerará "enviadas" esas checadas; en la Fase 2 se pueden volver a pedir reiniciando el stamp o con el comando `DATA QUERY ATTLOG`.

## 3. Publicar (en la PC de desarrollo)

Desde la carpeta de la solución.

**Autocontenida** (recomendada; no requiere instalar .NET 8 en el servidor, ~180 MB):

```powershell
dotnet publish .\Biometricos.ReceptorADMS\Biometricos.ReceptorADMS.csproj -c Release -r win-x64 --self-contained true -o C:\Publicar\ReceptorADMS_autocontenido
```

**Dependiente del framework** (solo si el servidor tiene el Hosting Bundle de .NET 8, ~90 MB):

```powershell
dotnet publish .\Biometricos.ReceptorADMS\Biometricos.ReceptorADMS.csproj -c Release -o C:\Publicar\ReceptorADMS
```

También se puede hacer desde Visual Studio: clic derecho en el proyecto → **Publicar** → **Carpeta** (para autocontenida: *Modo de implementación* = **Independiente**, *Tiempo de ejecución* = **win-x64**).

Se publica fuera del repositorio para no subir binarios a Git. La publicación incluye el `web.config` que necesita IIS y la carpeta `clidriver` (driver de IBM).

Para llevarla al servidor, comprimirla **completa** (incluye `appsettings.json` y `conexion.json`, que se necesitan en una instalación nueva):

```powershell
$o = "C:\Publicar\ReceptorADMS_autocontenido"
Compress-Archive -Path "$o\*" -DestinationPath "$o.zip" -Force
```

`conexion.json` va con la cadena de **desarrollo** y la contraseña: no compartir el zip fuera de TI. Al **actualizar** un servidor que ya funciona, no reemplazar esos dos archivos (sección 8).

## 4. Crear el sitio en IIS

> Debe ser un **sitio propio en su puerto** (no una aplicación dentro de *Default Web Site*), porque el aparato siempre llama a `/iclock/...` en la raíz.

Copiar el contenido de la publicación a la carpeta del sitio. En esta guía se usa `C:\inetpub\ReceptorADMS`; puede ser otra (en el servidor de pruebas 192.9.7.23 es `D:\Sitios\ReceptorADMS`): en ese caso cambiar la ruta en todos los comandos.

PowerShell **como administrador**:

```powershell
$appcmd = "$env:windir\System32\inetsrv\appcmd.exe"
& $appcmd add apppool /name:ReceptorADMS /managedRuntimeVersion:"" /startMode:AlwaysRunning
& $appcmd set apppool ReceptorADMS /processModel.idleTimeout:00:00:00 /recycling.disallowOverlappingRotation:true
& $appcmd set apppool ReceptorADMS /processModel.loadUserProfile:true /enable32BitAppOnWin64:false
& $appcmd add site /name:ReceptorADMS /bindings:"http/*:8081:" /physicalPath:"C:\inetpub\ReceptorADMS"
& $appcmd set app "ReceptorADMS/" /applicationPool:ReceptorADMS
```

Qué hace cada ajuste:

| Ajuste | Para qué |
|---|---|
| `managedRuntimeVersion:""` | *Sin código administrado*: ASP.NET Core no usa el CLR clásico |
| `startMode:AlwaysRunning` e `idleTimeout:0` | Que IIS no apague el receptor por inactividad |
| `disallowOverlappingRotation:true` | Que al reciclar no haya dos procesos escribiendo el mismo log |
| `loadUserProfile:true` | Carga el perfil de la cuenta del grupo; el driver de IBM cifra datos de conexión. Quedó activado en el servidor de pruebas |
| `enable32BitAppOnWin64:false` | El driver de IBM solo existe en 64 bits |

> El driver de IBM es de **64 bits**: el grupo de aplicaciones debe tener *Habilitar aplicaciones de 32 bits* = **False** (es el valor por defecto).

**Permiso para escribir el log** (la identidad del grupo de aplicaciones necesita modificar la carpeta `Logs`):

```powershell
New-Item -ItemType Directory -Force "C:\inetpub\ReceptorADMS\Logs"
icacls "C:\inetpub\ReceptorADMS\Logs" /grant "IIS AppPool\ReceptorADMS:(OI)(CI)M"
```

### Alternativa: crear el sitio desde el Administrador de IIS

1. **Grupos de aplicaciones → Agregar**: nombre `ReceptorADMS`, versión de .NET CLR **Sin código administrado**.
2. En la **Configuración avanzada** del grupo: *Modo de inicio* = **AlwaysRunning**; *Tiempo de espera de inactividad* = **0**; *Deshabilitar reciclaje superpuesto* = **True**; *Cargar perfil de usuario* = **True**; *Habilitar aplicaciones de 32 bits* = **False**.
3. **Sitios → Agregar sitio web**: nombre `ReceptorADMS`, grupo `ReceptorADMS`, ruta `C:\inetpub\ReceptorADMS`, enlace **http**, puerto **8081**.
4. Dar el permiso a la carpeta `Logs` con el comando `icacls` de arriba.

## 5. Abrir el puerto en el firewall

PowerShell como administrador:

```powershell
New-NetFirewallRule -DisplayName "Receptor ADMS (8081)" -Direction Inbound -Protocol TCP -LocalPort 8081 -Action Allow
```

## 6. Verificar

En el navegador del equipo donde está IIS:

- `http://localhost:8081/` → debe mostrar **"Receptor ADMS activo"** y la BD (`9089` desarrollo / `9090` producción).
- `http://localhost:8081/api/bd/prueba` → **"Conexión correcta ... Biométricos registrados: N"**.
- `http://localhost:8081/api/estado` → cada SenseFace conectado, con su última conexión y checadas guardadas.
- `http://localhost:8081/swagger` → lista de endpoints. Con **Try it out** se pueden enviar peticiones de prueba como si fuera el aparato.

Cada petición queda registrada en `C:\inetpub\ReceptorADMS\Logs\trafico_AAAAMMDD.log`.

## 7. Configurar el SenseFace 3A

Los nombres exactos de los menús pueden variar según el firmware:

1. Cambiar el protocolo de comunicación de **AC Push** a **TA Push (ADMS)**. Normalmente el aparato se reinicia.
2. En **COMM → Configuración del servidor en la nube (Cloud Server Setting)**:
   - Modo / tipo de servidor: **ADMS**
   - Nombre de dominio: **desactivado** (usaremos IP)
   - Dirección del servidor: **IP en la red del equipo con IIS** (la que muestra `ipconfig`). **No usar `localhost`**: para el aparato, *localhost* es él mismo.
   - Puerto: **8081**
   - Proxy: **desactivado**
3. Revisar que la fecha, la hora y la zona horaria del aparato sean correctas.
4. Anotar el **número de serie (SN)**. Aparece en *Información del sistema* y en cada petición del log.

En el log deben verse peticiones `GET /iclock/cdata?SN=...&options=all` y `GET /iclock/getrequest`. Al checar con un empleado debe llegar un `POST /iclock/cdata?...&table=ATTLOG`.

**Entregar el log del día al equipo de desarrollo para la Fase 2.**

### Pasar a producción: dónde cambiar la IP y la BD

Hoy el receptor corre en el servidor de pruebas `192.9.7.23:8081` apuntando a la BD de **desarrollo**. Al instalarlo en el servidor definitivo y pasar a producción, cambiar en **4 lugares** (`IP_SERVIDOR` = IP del servidor con IIS; `PUERTO` = el del sitio en IIS):

| # | Dónde | Qué cambiar |
|---|---|---|
| 1 | **Cada SenseFace**: *Comunicación → Servidor en la nube* | Dirección del servidor = `IP_SERVIDOR`, Puerto = `PUERTO`. HTTPS apagado. El aparato se reconecta solo (si no, reiniciarlo) |
| 2 | **App de biométricos**: `App.config`, sección `appSettings` | `<add key="ReceptorADMS" value="http://IP_SERVIDOR:PUERTO" />` |
| 3 | **Receptor**: `appsettings.json` | Con `IpsDesdeBD` = `true` no hay que poner las IPs de los SenseFace (se toman de la BD). `IpsApp` = IPs de las PCs que usan la app de biométricos (para enrolar) |
| 4 | **Receptor**: `conexion.json` | Comentar la línea de DESARROLLO (9089) y descomentar la de PRODUCCION (9090). Reiniciar el sitio en IIS |

Además: abrir `PUERTO` en el firewall del servidor (sección 5) y registrar cada SenseFace en Terminales con su **Serie PUSH** en la BD de producción.

## 8. Actualizar a una nueva versión

PowerShell como administrador:

```powershell
& "$env:windir\System32\inetsrv\appcmd.exe" stop apppool ReceptorADMS
```

Borrar los archivos del sitio **excepto** `appsettings.json`, `conexion.json` y la carpeta `Logs`. Descomprimir la publicación nueva en otra carpeta y copiar todo **menos** `appsettings.json` y `conexion.json` (los del servidor ya tienen sus IPs y su base). Si la versión nueva agrega opciones en `appsettings.json`, agregarlas a mano. Después:

```powershell
& "$env:windir\System32\inetsrv\appcmd.exe" start apppool ReceptorADMS
```

Mientras el receptor está detenido, el aparato guarda las checadas y las reenvía cuando vuelve a responder.

## 9. Problemas comunes

| Síntoma | Causa probable | Solución |
|---|---|---|
| Error **500.19** | Falta el módulo de ASP.NET Core en IIS | Instalar un *Hosting Bundle* y ejecutar `iisreset` |
| Error **500.31** *ANCM Failed to Find Native Dependencies* | El servidor no tiene .NET 8 | Usar la publicación **autocontenida** (sección 3) o instalar el Hosting Bundle de .NET 8 |
| `/api/bd/prueba`: **SQL0902 ... There are no context policies. Function: AESEncryptADONET** | Falta *Visual C++ 2013 Redistributable (x64)* | Instalarlo y reciclar el grupo de aplicaciones. Si sigue, revisar *Cargar perfil de usuario* = True y, como último recurso, reiniciar el servidor |
| Error **500.30** | La aplicación falla al iniciar | En `web.config` poner `stdoutLogEnabled="true"`, crear la carpeta `logs`, reproducir el error y revisar el archivo `logs\stdout_*.log` |
| No se crea el log de tráfico | Faltan permisos | Ejecutar el `icacls` de la sección 4 |
| El aparato no se conecta | Firewall o IP incorrecta | Probar `http://<IP>:8081/` desde otra PC de la red |
| No aparece `/swagger` | Swagger desactivado | Revisar `Receptor:HabilitarSwagger` en `appsettings.json` |

## 10. Desinstalar

PowerShell como administrador:

```powershell
& "$env:windir\System32\inetsrv\appcmd.exe" delete site ReceptorADMS
& "$env:windir\System32\inetsrv\appcmd.exe" delete apppool ReceptorADMS
Remove-NetFirewallRule -DisplayName "Receptor ADMS (8081)"
```

---

### Correrlo manualmente para depurar

- **Visual Studio:** marcar `Biometricos.ReceptorADMS` como proyecto de inicio y presionar F5. Se abre una consola en el puerto 8081 y Swagger queda en `http://localhost:8081/swagger`. **No usar al mismo tiempo que el sitio de IIS**, porque los dos usan el puerto 8081.
- **Línea de comandos:** `dotnet run --project .\Biometricos.ReceptorADMS\Biometricos.ReceptorADMS.csproj`

El proyecto también puede instalarse como servicio Windows si en algún momento se prefiere en lugar de IIS (`sc.exe create ... binPath= <ruta al .exe>`).
