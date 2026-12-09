using System.Text.Json;

namespace Biometricos.ReceptorADMS;

// Usuario registrado en un aparato (sin plantillas, solo qué tiene)
public class UsuarioAparato
{
    public string Pin { get; set; } = "";
    public string Nombre { get; set; } = "";
    public int Privilegio { get; set; }
    public string Tarjeta { get; set; } = "";
    public SortedSet<int> Huellas { get; set; } = new(); // dedos (FID)
    public bool Rostro { get; set; }
    public DateTime Actualizado { get; set; }
}

// Usuarios por aparato en archivo (Logs\usuarios.json)
public class UsuariosAparatos
{
    readonly string archivo;
    readonly object candado = new();
    readonly Dictionary<string, Dictionary<string, UsuarioAparato>> datos;

    public UsuariosAparatos(string carpeta)
    {
        archivo = Path.Combine(carpeta, "usuarios.json");
        datos = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(archivo))
            {
                var leido = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, UsuarioAparato>>>(File.ReadAllText(archivo));
                if (leido != null)
                    foreach (var (sn, u) in leido) datos[sn] = u;
            }
        }
        catch { /* archivo dañado: se empieza de nuevo */ }
    }

    public List<UsuarioAparato> Listar(string sn)
    {
        lock (candado)
            return datos.TryGetValue(sn, out var u)
                ? u.Values.OrderBy(x => x.Pin.Length).ThenBy(x => x.Pin).ToList()
                : new List<UsuarioAparato>();
    }

    // Procesa líneas USER / FP / FACE / BIODATA que sube el aparato; regresa cuántas usó
    public int ProcesarLineas(string sn, IEnumerable<string> lineas)
    {
        int usadas = 0;
        lock (candado)
        {
            foreach (var l in lineas)
            {
                int esp = l.IndexOf(' ');
                if (esp <= 0) continue;
                var tipo = l[..esp].Trim().ToUpperInvariant();
                if (tipo is not ("USER" or "FP" or "FACE" or "BIODATA")) continue;

                var campos = Campos(l[(esp + 1)..]);
                var pin = Valor(campos, "PIN");
                if (string.IsNullOrWhiteSpace(pin)) continue;
                var u = Obtener(sn, pin);

                switch (tipo)
                {
                    case "USER":
                        // llega antes que sus huellas: se reinicia lo que tiene
                        u.Huellas.Clear();
                        u.Rostro = false;
                        u.Nombre = Valor(campos, "Name");
                        u.Privilegio = int.TryParse(Valor(campos, "Pri"), out var pri) ? pri : 0;
                        u.Tarjeta = Valor(campos, "Card");
                        break;
                    case "FP":
                        if (int.TryParse(Valor(campos, "FID"), out var fid)) u.Huellas.Add(fid);
                        break;
                    case "FACE":
                        u.Rostro = true;
                        break;
                    case "BIODATA":
                        // Type 1 = huella, 2 / 9 = rostro
                        var t = Valor(campos, "Type");
                        if (t == "1" && int.TryParse(Valor(campos, "No"), out var no)) u.Huellas.Add(no);
                        else if (t is "2" or "9") u.Rostro = true;
                        break;
                }
                u.Actualizado = DateTime.Now;
                usadas++;
            }
            if (usadas > 0) Guardar();
        }
        return usadas;
    }

    // Alta confirmada por el aparato
    public void Registrar(string sn, string pin, string nombre, int privilegio)
    {
        lock (candado)
        {
            var u = Obtener(sn, pin);
            u.Nombre = nombre;
            u.Privilegio = privilegio;
            u.Actualizado = DateTime.Now;
            Guardar();
        }
    }

    public void Quitar(string sn, string pin)
    {
        lock (candado)
        {
            if (datos.TryGetValue(sn, out var u) && u.Remove(pin))
                Guardar();
        }
    }

    // Tras una consulta completa: quita los que el aparato ya no reportó
    public int QuitarAnteriores(string sn, DateTime desde)
    {
        lock (candado)
        {
            if (!datos.TryGetValue(sn, out var u)) return 0;
            var viejos = u.Values.Where(x => x.Actualizado < desde).Select(x => x.Pin).ToList();
            foreach (var pin in viejos) u.Remove(pin);
            if (viejos.Count > 0) Guardar();
            return viejos.Count;
        }
    }

    // Antes de pedir la lista completa al aparato
    public void Limpiar(string sn)
    {
        lock (candado)
        {
            if (datos.Remove(sn)) Guardar();
        }
    }

    UsuarioAparato Obtener(string sn, string pin)
    {
        if (!datos.TryGetValue(sn, out var u))
            datos[sn] = u = new Dictionary<string, UsuarioAparato>();
        if (!u.TryGetValue(pin, out var usuario))
            u[pin] = usuario = new UsuarioAparato { Pin = pin };
        return usuario;
    }

    // "PIN=1\tName=X" -> diccionario (sin importar mayúsculas)
    static Dictionary<string, string> Campos(string texto)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parte in texto.Split('\t'))
        {
            int igual = parte.IndexOf('=');
            if (igual > 0) d[parte[..igual].Trim()] = parte[(igual + 1)..].Trim();
        }
        return d;
    }

    static string Valor(Dictionary<string, string> d, string clave) => d.TryGetValue(clave, out var v) ? v : "";

    void Guardar()
    {
        var tmp = archivo + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(datos, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, archivo, true);
    }
}
