using System.Globalization;
using System.Net;
using System.Text;
using Biometricos.ReceptorADMS;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory // necesario en IIS o como servicio
});

// Cadena de conexión en archivo aparte (no se sube a Git)
builder.Configuration.AddJsonFile("conexion.json", optional: true, reloadOnChange: false);

// Permite correr también como servicio Windows (en IIS o consola no hace nada)
builder.Host.UseWindowsService(o => o.ServiceName = "ReceptorADMS");

var cfg = builder.Configuration.GetSection("Receptor");
int puerto = cfg.GetValue("Puerto", 8081);
var ipsPermitidas = LeerIps(cfg, "IpsPermitidas");
bool swaggerSoloLocal = cfg.GetValue("SwaggerSoloLocal", true);
long maxBytesPeticion = cfg.GetValue("MaxBytesPeticion", 10L * 1024 * 1024);
bool guardarChecadas = cfg.GetValue("GuardarChecadas", false);
bool validarIpAparato = cfg.GetValue("ValidarIpAparato", true);
int toleranciaFuturoMin = cfg.GetValue("ToleranciaFuturoMin", 10);
// IPs de las PCs con la app de biométricos que pueden mandar comandos (el mismo equipo siempre puede)
var ipsApp = LeerIps(cfg, "IpsApp");
int maxComandos = cfg.GetValue("MaxComandosPorPeticion", 10);
// Además de IpsPermitidas, aceptar las IPs de los aparatos PUSH registrados en la BD
bool ipsDesdeBD = cfg.GetValue("IpsDesdeBD", false);
int minutosIpsBD = cfg.GetValue("MinutosIpsDesdeBD", 5);

// En IIS el puerto lo define el sitio; fuera de IIS se usa el de appsettings
bool enIIS = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APP_POOL_ID"));
if (!enIIS)
    builder.WebHost.ConfigureKestrel(k =>
    {
        k.ListenAnyIP(puerto);
        k.Limits.MaxRequestBodySize = maxBytesPeticion;
    });
builder.Services.Configure<IISServerOptions>(o => o.MaxRequestBodySize = maxBytesPeticion);

var log = new LogTrafico(cfg.GetValue("CarpetaLog", "Logs")!, cfg.GetValue("MaxBytesBody", 65536));
var estado = new EstadoAparatos(log.Carpeta);
var cola = new ColaComandos(log.Carpeta);
var usuarios = new UsuariosAparatos(log.Carpeta);
builder.Services.AddSingleton(log);
builder.Services.AddSingleton(estado);

var cadena = builder.Configuration.GetConnectionString("Informix");
RepositorioChecadas? repo = string.IsNullOrWhiteSpace(cadena) ? null : new RepositorioChecadas(cadena);

bool swagger = cfg.GetValue("HabilitarSwagger", true);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o => o.SwaggerDoc("v1", new OpenApiInfo
{
    Title = "Receptor ADMS - Biométricos PJBC",
    Version = "v1",
    Description = "Endpoints del protocolo ZKTeco TA Push (ADMS). Los llama el biométrico; " +
                  "aquí se pueden probar simulando al aparato. Todo queda en el log de tráfico."
}));

var app = builder.Build();
var opcionesSaludo = cfg.GetSection("OpcionesSaludo").Get<string[]>() ?? Array.Empty<string>();

if (guardarChecadas && repo == null)
{
    app.Logger.LogWarning("GuardarChecadas está activo pero no hay cadena de conexión (conexion.json). Solo se registrará en el log.");
    guardarChecadas = false;
}

// IpsPermitidas e IpsApp se aplican al guardar appsettings.json, sin reiniciar
foreach (var fuente in builder.Configuration.Sources.OfType<Microsoft.Extensions.Configuration.FileConfigurationSource>())
    fuente.OnLoadException = e => e.Ignore = true; // un archivo a medio guardar no tumba el receptor
Microsoft.Extensions.Primitives.ChangeToken.OnChange(app.Configuration.GetReloadToken, () =>
{
    var seccion = app.Configuration.GetSection("Receptor");
    if (!seccion.Exists())
    {
        app.Logger.LogWarning("appsettings.json no se pudo leer (¿JSON mal escrito?). Se conservan las IPs anteriores.");
        return;
    }
    var permitidas = LeerIps(seccion, "IpsPermitidas");
    var deApp = LeerIps(seccion, "IpsApp");
    if (!permitidas.SetEquals(ipsPermitidas) || !deApp.SetEquals(ipsApp))
        app.Logger.LogInformation("IPs actualizadas. IpsPermitidas: {P}. IpsApp: {A}",
            permitidas.Count == 0 ? "(ninguna)" : string.Join(", ", permitidas),
            deApp.Count == 0 ? "(ninguna)" : string.Join(", ", deApp));
    ipsPermitidas = permitidas;
    ipsApp = deApp;
});

IpsAparatosPush? ipsPush = null;
if (ipsDesdeBD && repo == null)
    app.Logger.LogWarning("IpsDesdeBD está activo pero no hay cadena de conexión (conexion.json). Solo se usará IpsPermitidas.");
else if (ipsDesdeBD)
{
    ipsPush = new IpsAparatosPush(repo!, app.Logger, minutosIpsBD);
    await ipsPush.RecargarAsync(TimeSpan.Zero);
}

// Swagger y pruebas de BD solo desde el mismo equipo
app.Use(async (ctx, next) =>
{
    bool soloLocal = ctx.Request.Path.StartsWithSegments("/swagger") || ctx.Request.Path.StartsWithSegments("/api/bd");
    if (soloLocal && swaggerSoloLocal && !EsLocal(ctx))
    {
        ctx.Response.StatusCode = 404;
        return;
    }
    await next();
});

if (swagger)
{
    app.UseSwagger();
    app.UseSwaggerUI(o => o.DocumentTitle = "Receptor ADMS");
}

// Comandos y usuarios: solo desde el mismo equipo o las PCs de IpsApp
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api/aparatos") && !EsLocal(ctx) && !ipsApp.Contains(IpCliente(ctx)))
    {
        await Responder(ctx, "Prohibido", 403);
        return;
    }
    await next();
});

// Filtro de IPs, captura de body y log de todo lo que llega a /iclock
app.Use(async (ctx, next) =>
{
    if (!ctx.Request.Path.StartsWithSegments("/iclock"))
    {
        await next();
        return;
    }

    var ip = IpCliente(ctx);
    // El mismo equipo siempre puede (pruebas desde Swagger)
    bool filtrar = ipsPermitidas.Count > 0 || ipsPush != null;
    if (filtrar && !EsLocal(ctx) && !ipsPermitidas.Contains(ip)
        && !(ipsPush != null && await ipsPush.PermiteAsync(ip)))
    {
        await Responder(ctx, "Prohibido", 403);
        await RegistrarSeguro(ctx, Array.Empty<byte>(), ipsPush == null
            ? $"RECHAZADA: la IP {ip} no está en IpsPermitidas"
            : $"RECHAZADA: la IP {ip} no está en IpsPermitidas ni es de un aparato PUSH activo en la BD");
        return;
    }

    byte[] body;
    try
    {
        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        body = ms.ToArray();
    }
    catch (BadHttpRequestException ex)
    {
        await Responder(ctx, "Petición demasiado grande", ex.StatusCode);
        await RegistrarSeguro(ctx, Array.Empty<byte>(), $"RECHAZADA: {ex.Message}");
        return;
    }
    ctx.Items["body"] = body;

    try
    {
        await next();
    }
    finally
    {
        var sn = ctx.Request.Query["SN"].ToString();
        if (!string.IsNullOrWhiteSpace(sn))
            await estado.ActualizarAsync(sn, ip, importante: false);
        await RegistrarSeguro(ctx, body, ctx.Items["nota"] as string);
    }
});

const string TagAparato = "Aparato (TA Push)";
const string TagMonitoreo = "Monitoreo";

// Saludo inicial o consulta simple
app.MapGet("/iclock/cdata", async (
        [FromQuery(Name = "SN")] string? sn,
        [FromQuery(Name = "options")] string? options,
        [FromQuery(Name = "pushver")] string? pushver,
        HttpContext ctx) =>
    {
        if (string.Equals(options, "all", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(sn))
                await estado.ActualizarAsync(sn, IpCliente(ctx), true, (e, t) => e.UltimoSaludo = t);
            var texto = $"GET OPTION FROM: {sn}\n" + string.Join("\n", opcionesSaludo) + "\n";
            await Responder(ctx, texto);
            return;
        }
        await Responder(ctx, "OK");
    })
    .WithTags(TagAparato)
    .WithSummary("Saludo inicial del aparato")
    .WithDescription("Con options=all responde la configuración (stamps, zona horaria, etc.). Sin options responde OK.")
    .Produces<string>(200, "text/plain")
    .WithOpenApi(op => Parametros(op,
        ("SN", "Número de serie del aparato", "PRUEBA123"),
        ("options", "'all' para pedir la configuración", "all"),
        ("pushver", "Versión del protocolo PUSH del firmware", "2.4.1")));

// Datos del aparato: ATTLOG (checadas), OPERLOG, fotos, etc.
app.MapPost("/iclock/cdata", async (
        [FromQuery(Name = "SN")] string? sn,
        [FromQuery(Name = "table")] string? table,
        [FromQuery(Name = "Stamp")] string? stamp,
        HttpContext ctx) =>
    {
        var body = ctx.Items["body"] as byte[] ?? Array.Empty<byte>();
        var lineas = Encoding.UTF8.GetString(body).Split('\n')
            .Select(l => l.TrimEnd('\r')).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();

        if (!string.Equals(table, "ATTLOG", StringComparison.OrdinalIgnoreCase))
        {
            // Usuarios, huellas y rostros que sube el aparato (OPERLOG, BIODATA...)
            if (!string.IsNullOrWhiteSpace(sn))
            {
                int n = usuarios.ProcesarLineas(sn, lineas);
                if (n > 0) ctx.Items["nota"] = $"Datos de usuarios actualizados: {n} línea(s)";
            }
            await Responder(ctx, "OK");
            return;
        }

        // Fase 1: solo log
        if (!guardarChecadas)
        {
            ctx.Items["nota"] = "No se guardó en BD (GuardarChecadas = false)";
            await Responder(ctx, $"OK: {lineas.Count}");
            return;
        }

        await ProcesarAttlog(ctx, sn ?? "", lineas);
    })
    .WithTags(TagAparato)
    .WithSummary("Envío de datos del aparato (checadas, usuarios, fotos)")
    .WithDescription("table=ATTLOG: una checada por línea, campos separados por TAB: PIN, fecha hora, estado, verificación... " +
                     "Se guardan en reporte1 si el SN está registrado en config_biometricosn.num_serie. " +
                     "Responde 'OK: <n>' o 'ERROR: ...' (el aparato reintenta). Otras tablas: responde OK.")
    .Produces<string>(200, "text/plain")
    .WithOpenApi(op =>
    {
        Parametros(op,
            ("SN", "Número de serie del aparato", "PRUEBA123"),
            ("table", "ATTLOG, OPERLOG, ATTPHOTO...", "ATTLOG"),
            ("Stamp", "Marca del último registro enviado", "9999"));
        return CuerpoTexto(op, "Registros separados por TAB, uno por línea",
            "1234\t2026-12-03 08:01:15\t255\t1\t0\t0\n5678\t2026-12-03 08:02:40\t255\t1\t0\t0\n");
    });

// El aparato pregunta si hay comandos pendientes
app.MapGet("/iclock/getrequest", async ([FromQuery(Name = "SN")] string? sn, HttpContext ctx) =>
    {
        var pendientes = string.IsNullOrWhiteSpace(sn) ? new List<Comando>() : cola.Tomar(sn, maxComandos);
        if (pendientes.Count == 0)
        {
            await Responder(ctx, "OK");
            return;
        }
        ctx.Items["nota"] = "Comandos enviados: " + string.Join(", ", pendientes.Select(c => $"{c.Id} ({c.Descripcion})"));
        await Responder(ctx, string.Concat(pendientes.Select(c => $"C:{c.Id}:{c.Texto}\n")));
    })
    .WithTags(TagAparato)
    .WithSummary("El aparato pregunta si hay comandos pendientes")
    .WithDescription("Responde OK (sin comandos) o C:<id>:<comando>.")
    .Produces<string>(200, "text/plain")
    .WithOpenApi(op => Parametros(op, ("SN", "Número de serie del aparato", "PRUEBA123")));

// Resultado de comandos: una línea por comando, ID=1&Return=0&CMD=DATA
app.MapPost("/iclock/devicecmd", async ([FromQuery(Name = "SN")] string? sn, HttpContext ctx) =>
    {
        var body = ctx.Items["body"] as byte[] ?? Array.Empty<byte>();
        var nota = new StringBuilder();
        foreach (var linea in Encoding.UTF8.GetString(body).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(linea);
            if (!int.TryParse(q.GetValueOrDefault("ID").ToString(), out var id)
                || !int.TryParse(q.GetValueOrDefault("Return").ToString(), out var ret)
                || string.IsNullOrWhiteSpace(sn))
                continue;
            var c = cola.Responder(sn, id, ret);
            nota.AppendLine($"Comando {id}: Return={ret}" + (c == null ? " (no está en la cola)" : $" -> {c.Estado} ({c.Descripcion})"));
            if (c is { Estado: "OK" }) AplicarResultado(sn, c);
        }
        if (nota.Length > 0) ctx.Items["nota"] = nota.ToString().TrimEnd();
        await Responder(ctx, "OK");
    })
    .WithTags(TagAparato)
    .WithSummary("El aparato informa el resultado de un comando")
    .Produces<string>(200, "text/plain")
    .WithOpenApi(op =>
    {
        Parametros(op, ("SN", "Número de serie del aparato", "PRUEBA123"));
        return CuerpoTexto(op, "Resultado del comando", "ID=1&Return=0&CMD=DATA");
    });

// Cualquier otra ruta /iclock (ping, registry, etc.): se registra y se responde OK
app.MapMethods("/iclock/{**resto}", new[] { "GET", "POST" }, (HttpContext ctx) => Responder(ctx, "OK"))
    .ExcludeFromDescription();

// Última actividad de los aparatos (la usará la aplicación de biométricos)
app.MapGet("/api/estado", () => Results.Ok(estado.Todos))
    .WithTags(TagMonitoreo)
    .WithSummary("Última conexión, checadas y errores de cada aparato");

app.MapGet("/api/estado/{sn}", (string sn) =>
        estado.Buscar(sn) is { } e ? Results.Ok(e) : Results.NotFound())
    .WithTags(TagMonitoreo)
    .WithSummary("Estado de un aparato por número de serie");

// ---- Fase 4: usuarios y comandos (solo mismo equipo o IpsApp) ----
const string TagUsuarios = "Usuarios y comandos";

app.MapGet("/api/aparatos/{sn}/usuarios", (string sn) => Results.Ok(usuarios.Listar(sn)))
    .WithTags(TagUsuarios)
    .WithSummary("Usuarios conocidos del aparato (lo que el aparato ha reportado)");

app.MapPost("/api/aparatos/{sn}/usuarios", async (string sn, AltaUsuario alta, HttpContext ctx) =>
    {
        if (await ValidarAparato(sn) is { } error) return error;
        var pin = (alta.Pin ?? "").Trim();
        if (!EsPinValido(pin)) return Results.BadRequest("PIN inválido: solo números, 1 a 9 dígitos");
        var nombre = LimpiarNombre(alta.Nombre);
        int pri = alta.Privilegio == 14 ? 14 : 0;
        var texto = $"DATA UPDATE USERINFO PIN={pin}\tName={nombre}\tPri={pri}\tPasswd=\tCard=\tGrp=1\tTZ=0000000100000000\tVerify=0";
        return Results.Ok(cola.Agregar(sn, texto, $"Alta usuario {pin}", IpCliente(ctx)));
    })
    .WithTags(TagUsuarios)
    .WithSummary("Da de alta (o actualiza) un usuario en el aparato")
    .WithDescription("PIN = número de credencial. Privilegio 0 = usuario, 14 = administrador. Se entrega en el siguiente getrequest (unos segundos).");

app.MapDelete("/api/aparatos/{sn}/usuarios/{pin}", async (string sn, string pin, HttpContext ctx) =>
    {
        if (await ValidarAparato(sn) is { } error) return error;
        if (!EsPinValido(pin)) return Results.BadRequest("PIN inválido");
        return Results.Ok(cola.Agregar(sn, $"DATA DELETE USERINFO PIN={pin}", $"Baja usuario {pin}", IpCliente(ctx)));
    })
    .WithTags(TagUsuarios)
    .WithSummary("Borra un usuario del aparato (con sus huellas y rostro)");

app.MapPost("/api/aparatos/{sn}/usuarios/{pin}/captura", async (string sn, string pin, Captura captura, HttpContext ctx) =>
    {
        if (await ValidarAparato(sn) is { } error) return error;
        if (!EsPinValido(pin)) return Results.BadRequest("PIN inválido");
        bool rostro = string.Equals(captura.Tipo, "rostro", StringComparison.OrdinalIgnoreCase);
        int dedo = captura.Dedo is >= 0 and <= 9 ? captura.Dedo : 6;
        var texto = rostro
            ? $"ENROLL_BIO TYPE=9\tPIN={pin}\tCardNo=\tFID=0\tRETRY=3\tOVERWRITE=1"
            : $"ENROLL_FP PIN={pin}\tFID={dedo}\tRETRY=3\tOVERWRITE=1";
        return Results.Ok(cola.Agregar(sn, texto, rostro ? $"Captura rostro {pin}" : $"Captura huella {pin} dedo {dedo}", IpCliente(ctx)));
    })
    .WithTags(TagUsuarios)
    .WithSummary("Pone al aparato a capturar huella o rostro (experimental, depende del firmware)");

app.MapPost("/api/aparatos/{sn}/usuarios/consultar", async (string sn, HttpContext ctx) =>
    {
        if (await ValidarAparato(sn) is { } error) return error;
        return Results.Ok(cola.Agregar(sn, "DATA QUERY USERINFO", "Consultar usuarios", IpCliente(ctx)));
    })
    .WithTags(TagUsuarios)
    .WithSummary("Pide al aparato que suba su lista de usuarios");

app.MapGet("/api/aparatos/{sn}/comandos", (string sn, int? max) => Results.Ok(cola.Listar(sn, Math.Clamp(max ?? 50, 1, 500))))
    .WithTags(TagUsuarios)
    .WithSummary("Últimos comandos del aparato y su resultado");

app.MapGet("/api/aparatos/{sn}/comandos/{id:int}", (string sn, int id) =>
        cola.Buscar(id) is { } c && c.SN.Equals(sn, StringComparison.OrdinalIgnoreCase) ? Results.Ok(c) : Results.NotFound())
    .WithTags(TagUsuarios)
    .WithSummary("Estado de un comando (Pendiente, Enviado, OK, Error, Cancelado)");

app.MapDelete("/api/aparatos/{sn}/comandos/{id:int}", (string sn, int id) =>
        cola.Cancelar(sn, id) ? Results.Ok() : Results.NotFound("No existe o ya se envió"))
    .WithTags(TagUsuarios)
    .WithSummary("Cancela un comando que aún no se envía");

// Comando libre para pruebas: solo desde el mismo equipo
app.MapPost("/api/aparatos/{sn}/comandos", async (string sn, ComandoLibre libre, HttpContext ctx) =>
    {
        if (!EsLocal(ctx)) return Results.NotFound();
        if (await ValidarAparato(sn) is { } error) return error;
        var texto = (libre.Texto ?? "").Replace("\r", "").Replace("\n", "").Trim();
        if (texto.Length == 0) return Results.BadRequest("Comando vacío");
        return Results.Ok(cola.Agregar(sn, texto, "Comando libre", IpCliente(ctx)));
    })
    .WithTags(TagUsuarios)
    .WithSummary("Comando libre (solo pruebas desde el mismo equipo)");

// Prueba de conexión a la BD (solo lectura, solo desde el mismo equipo)
app.MapGet("/api/bd/prueba", async () =>
    {
        if (repo == null)
            return Results.Text("No hay cadena de conexión (conexion.json)", "text/plain", Encoding.UTF8, 500);
        try
        {
            return Results.Text(await repo.ProbarAsync(), "text/plain", Encoding.UTF8);
        }
        catch (Exception ex)
        {
            return Results.Text($"Error: {ex.Message}", "text/plain", Encoding.UTF8, 500);
        }
    })
    .WithTags(TagMonitoreo)
    .WithSummary("Prueba la conexión a la BD (solo lectura)");

// Para verificar que el receptor está arriba
app.MapGet("/", () => Results.Text(
        $"Receptor ADMS activo. Log: {log.Carpeta}\n" +
        (guardarChecadas ? $"Guardando checadas en BD: {repo!.Destino}" : "Sin guardar en BD (solo log)") +
        (swagger ? "\nDocumentación: /swagger" : ""),
        "text/plain", Encoding.UTF8))
    .ExcludeFromDescription();

app.Logger.LogInformation("Receptor ADMS iniciado ({Modo}). Log en {Carpeta}. {Bd}",
    enIIS ? "IIS" : $"puerto {puerto}", log.Carpeta,
    guardarChecadas ? $"Guardando en {repo!.Destino}" : "Sin guardar en BD");
app.Run();


// Guarda las checadas en reporte1. Solo responde OK si todo quedó guardado
async Task ProcesarAttlog(HttpContext ctx, string sn, List<string> lineas)
{
    var ip = IpCliente(ctx);
    var nota = new StringBuilder();

    async Task Fallar(string motivo)
    {
        nota.AppendLine($"ERROR: {motivo}");
        ctx.Items["nota"] = nota.ToString().TrimEnd();
        if (!string.IsNullOrWhiteSpace(sn))
            await estado.ActualizarAsync(sn, ip, true, (e, t) => { e.UltimoError = motivo; e.FechaUltimoError = t; });
        await Responder(ctx, $"ERROR: {motivo}"); // el aparato las conserva y reintenta
    }

    Aparato? aparato;
    try
    {
        aparato = await repo!.BuscarAparatoAsync(sn);
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Error al buscar el aparato {SN}", sn);
        await Fallar($"BD no disponible ({ex.Message})");
        return;
    }

    if (aparato == null)
    {
        await Fallar($"aparato {sn} no registrado en config_biometricosn.num_serie");
        return;
    }
    if (validarIpAparato && !string.IsNullOrWhiteSpace(aparato.Ip) && aparato.Ip != ip)
    {
        await Fallar($"la IP {ip} no coincide con la registrada ({aparato.Ip}) para {sn}");
        return;
    }

    // Interpreta cada línea: PIN \t yyyy-MM-dd HH:mm:ss \t ...
    var checadas = new List<Checada>();
    var limite = DateTime.Now.AddMinutes(toleranciaFuturoMin);
    foreach (var l in lineas)
    {
        var c = l.Split('\t');
        if (c.Length < 2 || !int.TryParse(c[0].Trim(), out var numInc)
            || !DateTime.TryParseExact(c[1].Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fh))
        {
            nota.AppendLine($"IGNORADA (formato o PIN no numérico): {l}");
            continue;
        }
        if (fh > limite)
        {
            nota.AppendLine($"DESCARTADA (hora en el futuro, reloj del aparato mal): {l}");
            continue;
        }
        checadas.Add(new Checada(numInc, fh));
    }

    try
    {
        var (insertadas, duplicadas) = await repo.GuardarAsync(aparato.Id, checadas);
        nota.Insert(0, $"Aparato id_biometrico={aparato.Id} ({aparato.Descripcion}). " +
                       $"Insertadas en reporte1: {insertadas}, ya existían: {duplicadas}\n");
        ctx.Items["nota"] = nota.ToString().TrimEnd();
        await estado.ActualizarAsync(sn, ip, true, (e, t) =>
        {
            e.UltimaChecada = t;
            e.ChecadasGuardadas += insertadas;
            e.ChecadasDuplicadas += duplicadas;
            e.UltimoError = null;
        });
        await Responder(ctx, $"OK: {lineas.Count}");
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Error al guardar checadas de {SN}", sn);
        await Fallar($"no se pudieron guardar ({ex.Message})");
    }
}

// El aparato confirmó el comando: actualiza la lista de usuarios
void AplicarResultado(string sn, Comando c)
{
    var t = c.Texto;
    string Campo(string clave)
    {
        foreach (var parte in t[(t.IndexOf(' ') + 1)..].Split('\t', ' '))
            if (parte.StartsWith(clave + "=", StringComparison.OrdinalIgnoreCase)) return parte[(clave.Length + 1)..];
        return "";
    }
    if (t.StartsWith("DATA UPDATE USERINFO", StringComparison.OrdinalIgnoreCase))
    {
        // el nombre puede tener espacios: se toma completo entre Name= y el siguiente TAB
        int i = t.IndexOf("\tName=", StringComparison.OrdinalIgnoreCase);
        var nombre = i < 0 ? "" : t[(i + 6)..].Split('\t')[0];
        usuarios.Registrar(sn, Campo("PIN"), nombre, int.TryParse(Campo("Pri"), out var p) ? p : 0);
    }
    else if (t.StartsWith("DATA DELETE USERINFO", StringComparison.OrdinalIgnoreCase))
        usuarios.Quitar(sn, Campo("PIN"));
    else if (t.Equals("DATA QUERY USERINFO", StringComparison.OrdinalIgnoreCase) && c.Enviado is { } enviado)
        usuarios.QuitarAnteriores(sn, enviado); // el aparato sube la lista antes de responder
}

// El aparato debe estar registrado en config_biometricosn
async Task<IResult?> ValidarAparato(string sn)
{
    if (repo == null) return null;
    try
    {
        return await repo.BuscarAparatoAsync(sn) == null
            ? Results.NotFound($"El aparato {sn} no está registrado en config_biometricosn.num_serie")
            : null;
    }
    catch (Exception ex)
    {
        return Results.Problem($"BD no disponible: {ex.Message}");
    }
}

static HashSet<string> LeerIps(IConfiguration seccion, string clave) =>
    (seccion.GetSection(clave).Get<string[]>() ?? Array.Empty<string>())
        .Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()).ToHashSet();

static bool EsPinValido(string pin) => pin.Length is >= 1 and <= 9 && pin.All(char.IsAsciiDigit);

// Sin TAB ni saltos (rompen el comando) y máximo 24 caracteres
static string LimpiarNombre(string? nombre)
{
    var limpio = new string((nombre ?? "").Where(ch => !char.IsControl(ch)).ToArray()).Trim();
    while (limpio.Contains("  ")) limpio = limpio.Replace("  ", " ");
    return limpio.Length > 24 ? limpio[..24].TrimEnd() : limpio;
}

async Task RegistrarSeguro(HttpContext ctx, byte[] body, string? nota)
{
    try
    {
        var respuesta = ctx.Items["respuesta"] as string ?? "(sin respuesta)";
        await log.RegistrarAsync(ctx, body, ctx.Response.StatusCode, respuesta, nota);
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "No se pudo escribir el log de tráfico");
    }
}

// IP del cliente en formato IPv4 (Kestrel la entrega como ::ffff:x.x.x.x)
static string IpCliente(HttpContext ctx)
{
    var ip = ctx.Connection.RemoteIpAddress;
    if (ip == null) return "";
    return (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
}

static bool EsLocal(HttpContext ctx)
{
    var ip = ctx.Connection.RemoteIpAddress;
    if (ip == null) return true; // IIS en proceso puede no darla en peticiones internas
    if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
    return IPAddress.IsLoopback(ip) || ip.Equals(ctx.Connection.LocalIpAddress);
}

// Respuesta en texto plano con Content-Length (sin chunked, algunos firmwares no lo aceptan)
static async Task Responder(HttpContext ctx, string texto, int codigo = 200)
{
    ctx.Items["respuesta"] = texto;
    var bytes = Encoding.UTF8.GetBytes(texto);
    ctx.Response.StatusCode = codigo;
    ctx.Response.ContentType = "text/plain";
    ctx.Response.ContentLength = bytes.Length;
    await ctx.Response.Body.WriteAsync(bytes);
}

// Swagger: descripción y ejemplo de los parámetros del query
static OpenApiOperation Parametros(OpenApiOperation op, params (string nombre, string desc, string ejemplo)[] datos)
{
    foreach (var (nombre, desc, ejemplo) in datos)
    {
        var p = op.Parameters.FirstOrDefault(x => x.Name == nombre);
        if (p == null) continue;
        p.Description = desc;
        p.Example = new OpenApiString(ejemplo);
    }
    return op;
}

// Swagger: body de texto plano (solo documentación, no afecta lo que acepta el endpoint)
static OpenApiOperation CuerpoTexto(OpenApiOperation op, string desc, string ejemplo)
{
    op.RequestBody = new OpenApiRequestBody
    {
        Description = desc,
        Content =
        {
            ["text/plain"] = new OpenApiMediaType
            {
                Schema = new OpenApiSchema { Type = "string" },
                Example = new OpenApiString(ejemplo)
            }
        }
    };
    return op;
}

record AltaUsuario(string? Pin, string? Nombre, int Privilegio = 0);
record Captura(string? Tipo = "huella", int Dedo = 6);
record ComandoLibre(string? Texto);
