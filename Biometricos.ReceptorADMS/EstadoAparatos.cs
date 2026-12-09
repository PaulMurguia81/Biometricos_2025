using System.Collections.Concurrent;
using System.Text.Json;

namespace Biometricos.ReceptorADMS;

// Última actividad de cada aparato (se guarda en estado.json para sobrevivir reinicios)
public class EstadoAparato
{
    public string SN { get; set; } = "";
    public string Ip { get; set; } = "";
    public DateTime UltimaConexion { get; set; }
    public DateTime? UltimoSaludo { get; set; }
    public DateTime? UltimaChecada { get; set; }
    public int ChecadasGuardadas { get; set; }
    public int ChecadasDuplicadas { get; set; }
    public string? UltimoError { get; set; }
    public DateTime? FechaUltimoError { get; set; }
}

public class EstadoAparatos
{
    private readonly string _archivo;
    private readonly ConcurrentDictionary<string, EstadoAparato> _datos;
    private readonly SemaphoreSlim _candado = new(1, 1);
    private DateTime _ultimoGuardado = DateTime.MinValue;

    public EstadoAparatos(string carpeta)
    {
        _archivo = Path.Combine(carpeta, "estado.json");
        _datos = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(_archivo))
                foreach (var e in JsonSerializer.Deserialize<List<EstadoAparato>>(File.ReadAllText(_archivo)) ?? new())
                    _datos[e.SN] = e;
        }
        catch { /* archivo dañado: se empieza de cero */ }
    }

    public IEnumerable<EstadoAparato> Todos => _datos.Values.OrderBy(e => e.SN);

    public EstadoAparato? Buscar(string sn) => _datos.TryGetValue(sn, out var e) ? e : null;

    // importante = guardar ya (saludo, checadas, error); si no, a lo más cada 30 s
    public async Task ActualizarAsync(string sn, string ip, bool importante, Action<EstadoAparato, DateTime>? cambio = null)
    {
        var ahora = DateTime.Now;
        var e = _datos.GetOrAdd(sn, s => new EstadoAparato { SN = s });
        lock (e)
        {
            e.Ip = ip;
            e.UltimaConexion = ahora;
            cambio?.Invoke(e, ahora);
        }

        if (importante || ahora - _ultimoGuardado > TimeSpan.FromSeconds(30))
            await GuardarAsync();
    }

    private async Task GuardarAsync()
    {
        await _candado.WaitAsync();
        try
        {
            _ultimoGuardado = DateTime.Now;
            var json = JsonSerializer.Serialize(Todos.ToList(), new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(_archivo, json);
        }
        catch { /* no debe tumbar la petición */ }
        finally
        {
            _candado.Release();
        }
    }
}
