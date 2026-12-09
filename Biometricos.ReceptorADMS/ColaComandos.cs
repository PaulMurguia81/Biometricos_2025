using System.Text.Json;

namespace Biometricos.ReceptorADMS;

// Comando para un aparato: se entrega en getrequest y el aparato responde en devicecmd
public class Comando
{
    public int Id { get; set; }
    public string SN { get; set; } = "";
    public string Texto { get; set; } = "";
    public string Descripcion { get; set; } = "";
    public string Estado { get; set; } = "Pendiente"; // Pendiente, Enviado, OK, Error
    public int? Retorno { get; set; }
    public string? Origen { get; set; }
    public DateTime Creado { get; set; }
    public DateTime? Enviado { get; set; }
    public DateTime? Respondido { get; set; }
}

// Cola de comandos en archivo (Logs\comandos.json), sin tablas en BD
public class ColaComandos
{
    const int MaxGuardados = 1000;
    readonly string archivo;
    readonly object candado = new();
    readonly List<Comando> lista;
    int ultimoId;

    public ColaComandos(string carpeta)
    {
        archivo = Path.Combine(carpeta, "comandos.json");
        lista = new List<Comando>();
        try
        {
            if (File.Exists(archivo))
                lista = JsonSerializer.Deserialize<List<Comando>>(File.ReadAllText(archivo)) ?? new();
        }
        catch { /* archivo dañado: se empieza de nuevo */ }
        ultimoId = lista.Count == 0 ? 0 : lista.Max(c => c.Id);
    }

    public Comando Agregar(string sn, string texto, string descripcion, string? origen)
    {
        lock (candado)
        {
            var c = new Comando
            {
                Id = ++ultimoId, SN = sn, Texto = texto, Descripcion = descripcion,
                Origen = origen, Creado = DateTime.Now
            };
            lista.Add(c);
            Guardar();
            return c;
        }
    }

    // Pendientes del aparato; quedan marcados como enviados
    public List<Comando> Tomar(string sn, int max)
    {
        lock (candado)
        {
            var pendientes = lista.Where(c => c.Estado == "Pendiente" && c.SN.Equals(sn, StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => c.Id).Take(max).ToList();
            if (pendientes.Count == 0) return pendientes;
            foreach (var c in pendientes) { c.Estado = "Enviado"; c.Enviado = DateTime.Now; }
            Guardar();
            return pendientes;
        }
    }

    public Comando? Responder(string sn, int id, int retorno)
    {
        lock (candado)
        {
            var c = lista.FirstOrDefault(x => x.Id == id && x.SN.Equals(sn, StringComparison.OrdinalIgnoreCase));
            if (c == null) return null;
            c.Retorno = retorno;
            // captura: solo 0 es éxito (otro valor = cancelada o fallida); demás comandos: negativo = error
            bool captura = c.Texto.StartsWith("ENROLL", StringComparison.OrdinalIgnoreCase);
            c.Estado = (captura ? retorno == 0 : retorno >= 0) ? "OK" : "Error";
            c.Respondido = DateTime.Now;
            Guardar();
            return Copiar(c);
        }
    }

    public Comando? Buscar(int id)
    {
        lock (candado)
        {
            var c = lista.FirstOrDefault(x => x.Id == id);
            return c == null ? null : Copiar(c);
        }
    }

    public List<Comando> Listar(string sn, int max)
    {
        lock (candado)
            return lista.Where(c => c.SN.Equals(sn, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.Id).Take(max).Select(Copiar).ToList();
    }

    // Cancela un comando que aún no se envía
    public bool Cancelar(string sn, int id)
    {
        lock (candado)
        {
            var c = lista.FirstOrDefault(x => x.Id == id && x.Estado == "Pendiente" && x.SN.Equals(sn, StringComparison.OrdinalIgnoreCase));
            if (c == null) return false;
            c.Estado = "Cancelado";
            c.Respondido = DateTime.Now;
            Guardar();
            return true;
        }
    }

    // Copia para no exponer el objeto interno fuera del candado
    static Comando Copiar(Comando c) => new()
    {
        Id = c.Id, SN = c.SN, Texto = c.Texto, Descripcion = c.Descripcion, Estado = c.Estado,
        Retorno = c.Retorno, Origen = c.Origen, Creado = c.Creado, Enviado = c.Enviado, Respondido = c.Respondido
    };

    void Guardar()
    {
        if (lista.Count > MaxGuardados)
            lista.RemoveRange(0, lista.Count - MaxGuardados);
        var tmp = archivo + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(lista, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, archivo, true);
    }
}

