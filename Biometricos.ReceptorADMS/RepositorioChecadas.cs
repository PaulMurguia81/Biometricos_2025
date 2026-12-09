using System.Data;
using Biometricos.ReceptorADMS.Entidades;
using TSJBC.CapaDatosI.Comunes;
using TSJBC.ManagerI;

namespace Biometricos.ReceptorADMS;

// Aparato registrado en config_biometricosn
public record Aparato(int Id, string Ip, string Status, string Descripcion);

// Checada ya interpretada del ATTLOG
public record Checada(int NumInc, DateTime FechaHora);

// Acceso a la BD (Informix) con el Manager (managerCore). Mismas tablas y valores que usa el Poleo
public class RepositorioChecadas
{
    private readonly string _cadena;

    public RepositorioChecadas(string cadena) => _cadena = cadena;

    // Servidor y base (sin usuario ni clave) para mostrar en el log
    public string Destino =>
        string.Join(";", _cadena.Split(';')
            .Where(p => p.StartsWith("Server=", StringComparison.OrdinalIgnoreCase)
                     || p.StartsWith("Database=", StringComparison.OrdinalIgnoreCase)));

    // Un Manager por operación: guarda conexión y transacción, no se comparte entre peticiones
    private ManagerI NuevoManager() => new(_cadena, (int)Proveedores.Informix11);

    public Task<Aparato?> BuscarAparatoAsync(string sn) => Task.Run(() =>
    {
        var a = NuevoManager()
            .obtenerColeccion<Config_Biometricosn>("num_serie", sn, true, false)
            .FirstOrDefault();
        return a == null ? null : new Aparato(
            a.id_biometrico ?? 0,
            a.ip_biometrico?.Trim() ?? "",
            a.status?.Trim() ?? "",
            a.descripcion?.Trim() ?? "");
    });

    // IPs de los aparatos PUSH activos (num_serie con letras, status A)
    public Task<HashSet<string>> ListarIpsPushAsync() => Task.Run(() =>
    {
        var ips = new HashSet<string>();
        foreach (var a in NuevoManager().obtenerColeccion<Config_Biometricosn>(false))
        {
            var ip = a.ip_biometrico?.Trim() ?? "";
            if (EsNumSeriePush(a.num_serie?.Trim() ?? "") && a.status?.Trim() == "A"
                && System.Net.IPAddress.TryParse(ip, out _))
                ips.Add(ip);
        }
        return ips;
    });

    // Mismo criterio que la app: letras y números, 5 a 50, con al menos una letra
    public static bool EsNumSeriePush(string sn) =>
        sn.Length is >= 5 and <= 50 && sn.All(char.IsAsciiLetterOrDigit) && sn.Any(char.IsAsciiLetter);

    // Inserta en reporte1 las que no existan, todo el lote en una transacción. Regresa (insertadas, duplicadas)
    public Task<(int insertadas, int duplicadas)> GuardarAsync(int idBiometrico, IReadOnlyList<Checada> checadas) => Task.Run(() =>
    {
        if (checadas.Count == 0)
            return (0, 0);

        var m = NuevoManager();
        var dueno = new object();
        m.comenzarTransaccionExterna(dueno);
        try
        {
            // Un num_transac por lote, igual que el Poleo
            var max = Escalar(m, "SELECT MAX(num_transac) FROM reporte1 " +
                                 "WHERE fecha >= (SELECT (TODAY - 1) FROM systables WHERE tabid = 1)")
                      ?? Escalar(m, "SELECT MAX(num_transac) FROM reporte1"); // sin registros recientes
            int numTransac = (max == null ? 0 : Convert.ToInt32(max)) + 1;

            int insertadas = 0, duplicadas = 0;
            foreach (var c in checadas)
            {
                var fecha = c.FechaHora.Date;
                var hora = c.FechaHora.ToString("HH:mm:ss");

                var existe = m.obtenerColeccion<Reporte1>(new Dictionary<string, object>
                {
                    ["num_inc"] = c.NumInc,
                    ["fecha"] = fecha,
                    ["hora"] = hora,
                    ["id_biometrico"] = idBiometrico
                }, false).Count > 0;
                if (existe)
                {
                    duplicadas++;
                    continue;
                }

                m.agregarRegistroSinId(new Reporte1
                {
                    fecha = fecha,
                    hora = hora,
                    actividad = "0000000001",
                    mensaje = "1",
                    num_inc = c.NumInc,
                    id_biometrico = idBiometrico,
                    num_transac = numTransac
                });
                insertadas++;
            }

            m.aceptarTransaccionExterna(dueno);
            return (insertadas, duplicadas);
        }
        catch
        {
            m.deshacerTransaccionExterna(dueno); // el aparato reenvía el lote completo
            throw;
        }
    });

    // Prueba de conexión (solo lectura)
    public Task<string> ProbarAsync() => Task.Run(() =>
    {
        var n = Escalar(NuevoManager(), "SELECT COUNT(*) FROM config_biometricosn");
        return $"Conexión correcta a {Destino}. Biométricos registrados: {n}";
    });

    // Primer valor de una consulta fija (sin datos externos); null si no hay
    private static object? Escalar(ManagerI m, string sql)
    {
        var dt = m.queryObtenerDT(sql);
        return dt.Rows.Count == 0 || dt.Rows[0][0] is DBNull ? null : dt.Rows[0][0];
    }
}
