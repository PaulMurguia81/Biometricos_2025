namespace Biometricos.ReceptorADMS;

// IPs de los aparatos PUSH registrados en la BD, en caché
public class IpsAparatosPush
{
    private readonly RepositorioChecadas _repo;
    private readonly ILogger _log;
    private readonly TimeSpan _vigencia;
    private readonly TimeSpan _espera = TimeSpan.FromSeconds(30); // mínimo entre consultas por IP desconocida
    private readonly SemaphoreSlim _candado = new(1, 1);
    private HashSet<string> _ips = new();
    private DateTime _ultimaConsulta = DateTime.MinValue;

    public IpsAparatosPush(RepositorioChecadas repo, ILogger log, int minutos)
    {
        _repo = repo;
        _log = log;
        _vigencia = TimeSpan.FromMinutes(Math.Max(1, minutos));
    }

    public IReadOnlyCollection<string> Ips => _ips;

    public async Task<bool> PermiteAsync(string ip)
    {
        if (DateTime.Now - _ultimaConsulta > _vigencia)
            await RecargarAsync(_vigencia);
        if (_ips.Contains(ip))
            return true;
        // Puede ser un aparato recién registrado
        await RecargarAsync(_espera);
        return _ips.Contains(ip);
    }

    // Vuelve a leer si la última consulta tiene más de "antiguedad"
    public async Task RecargarAsync(TimeSpan antiguedad)
    {
        await _candado.WaitAsync();
        try
        {
            if (DateTime.Now - _ultimaConsulta <= antiguedad)
                return;
            _ultimaConsulta = DateTime.Now; // también si falla, para no saturar la BD
            var nuevas = await _repo.ListarIpsPushAsync();
            if (!nuevas.SetEquals(_ips))
                _log.LogInformation("IPs de aparatos PUSH desde la BD: {Ips}", nuevas.Count == 0 ? "(ninguna)" : string.Join(", ", nuevas));
            _ips = nuevas;
        }
        catch (Exception ex)
        {
            // Se conserva la última lista buena
            _log.LogWarning("No se pudieron leer las IPs PUSH de la BD: {Error}", ex.Message);
        }
        finally
        {
            _candado.Release();
        }
    }
}
