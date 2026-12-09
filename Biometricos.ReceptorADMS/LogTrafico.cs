using System.Text;

namespace Biometricos.ReceptorADMS;

// Escribe en un archivo diario todo lo que llega del aparato y lo que se responde
public class LogTrafico
{
    private readonly string _carpeta;
    private readonly int _maxBytesBody;
    private readonly SemaphoreSlim _candado = new(1, 1);

    public LogTrafico(string carpeta, int maxBytesBody)
    {
        _carpeta = Path.IsPathRooted(carpeta) ? carpeta : Path.Combine(AppContext.BaseDirectory, carpeta);
        _maxBytesBody = maxBytesBody;
        Directory.CreateDirectory(_carpeta);
    }

    public string Carpeta => _carpeta;

    public async Task RegistrarAsync(HttpContext ctx, byte[] body, int estado, string respuesta, string? nota = null)
    {
        var r = ctx.Request;
        var sb = new StringBuilder();
        sb.AppendLine($"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} | {ctx.Connection.RemoteIpAddress}:{ctx.Connection.RemotePort} =====");
        sb.AppendLine($"{r.Method} {r.Path}{r.QueryString} {r.Protocol}");

        sb.AppendLine("Query:");
        foreach (var q in r.Query)
            sb.AppendLine($"  {q.Key} = {q.Value}");

        sb.AppendLine("Headers:");
        foreach (var h in r.Headers)
            sb.AppendLine($"  {h.Key}: {h.Value}");

        sb.AppendLine($"Body ({body.Length} bytes):");
        if (body.Length > 0)
            sb.AppendLine(FormatearBody(body));

        sb.AppendLine($"Respuesta ({estado}):");
        sb.AppendLine(respuesta);
        if (!string.IsNullOrEmpty(nota))
        {
            sb.AppendLine("Nota:");
            sb.AppendLine(nota);
        }
        sb.AppendLine();

        var archivo = Path.Combine(_carpeta, $"trafico_{DateTime.Now:yyyyMMdd}.log");
        await _candado.WaitAsync();
        try
        {
            await File.AppendAllTextAsync(archivo, sb.ToString(), Encoding.UTF8);
        }
        finally
        {
            _candado.Release();
        }
    }

    // Texto tal cual; si es binario (fotos, plantillas) se guarda en Base64
    private string FormatearBody(byte[] body)
    {
        var parte = body.Length > _maxBytesBody ? body[.._maxBytesBody] : body;
        var recorte = body.Length > _maxBytesBody ? $"\n[... recortado, {body.Length - _maxBytesBody} bytes más]" : "";

        if (EsTexto(parte))
            return Encoding.UTF8.GetString(parte) + recorte;

        return "[binario, Base64]\n" + Convert.ToBase64String(parte) + recorte;
    }

    private static bool EsTexto(byte[] datos)
    {
        int control = 0;
        foreach (var b in datos)
            if (b < 0x20 && b != (byte)'\t' && b != (byte)'\r' && b != (byte)'\n')
                control++;
        return control <= datos.Length / 100; // tolera muy pocos caracteres raros
    }
}
