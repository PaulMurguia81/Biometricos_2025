using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Web.Helpers;

namespace Biometricos.Clases
{
    // Aparatos PUSH (SenseFace): envían sus checadas al receptor ADMS, no usan zkemkeeper
    public static class AparatosPush
    {
        public const string MensajeNoAplica =
            "Este biométrico es PUSH (SenseFace): no se conecta por el puerto 4370.\n" +
            "Sus checadas llegan solas a la BD por el receptor ADMS.";

        // PUSH = número de serie con letras ("1" = aparato tradicional)
        public static bool EsNumSeriePush(string numSerie)
        {
            if (string.IsNullOrWhiteSpace(numSerie)) return false;
            string sn = numSerie.Trim();
            return sn.Length >= 5 && sn.Length <= 50
                && sn.All(char.IsLetterOrDigit) && sn.Any(char.IsLetter);
        }

        // Lista id -> SN; si falla la BD regresa vacía para no afectar lo actual
        public static Dictionary<int, string> Cargar(BD bd)
        {
            try { return bd.D_ListarPush(); }
            catch { return new Dictionary<int, string>(); }
        }

        // Texto corto del estado según el receptor
        public static string ResumenEstado(string numSerie)
        {
            string url = ConfigurationManager.AppSettings["ReceptorADMS"];
            if (string.IsNullOrWhiteSpace(url)) return "PUSH";

            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url.TrimEnd('/') + "/api/estado/" + Uri.EscapeDataString(numSerie));
                req.Timeout = 3000;
                req.ReadWriteTimeout = 3000;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream()))
                {
                    dynamic e = Json.Decode(sr.ReadToEnd());
                    string texto = e.ultimaConexion;
                    DateTimeOffset ultima;
                    if (texto == null || !DateTimeOffset.TryParse(texto, out ultima))
                        return "PUSH: sin conexión";

                    DateTime local = ultima.LocalDateTime;
                    if ((DateTime.Now - local).TotalMinutes <= 2)
                        return "PUSH: en línea";
                    return "PUSH: últ. " + local.ToString("dd/MM HH:mm");
                }
            }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse;
                if (r != null && r.StatusCode == HttpStatusCode.NotFound)
                    return "PUSH: sin conexión";
                return "PUSH: receptor sin respuesta";
            }
            catch
            {
                return "PUSH: receptor sin respuesta";
            }
        }

        #region USUARIOS (FASE 4): comandos al aparato por el receptor

        public class UsuarioPush
        {
            public string Pin = "", Nombre = "", Tarjeta = "";
            public int Privilegio;
            public List<int> Huellas = new List<int>();
            public bool Rostro;
        }

        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        static string Base(string sn)
        {
            string url = (ConfigurationManager.AppSettings["ReceptorADMS"] ?? "").Trim().TrimEnd('/');
            if (url == "") throw new InvalidOperationException("Falta la clave ReceptorADMS en App.config");
            return url + "/api/aparatos/" + Uri.EscapeDataString(sn);
        }

        static async Task<dynamic> PedirAsync(HttpMethod metodo, string url, object cuerpo = null)
        {
            using (var req = new HttpRequestMessage(metodo, url))
            {
                if (cuerpo != null)
                    req.Content = new StringContent(Json.Encode(cuerpo), Encoding.UTF8, "application/json");
                using (var resp = await http.SendAsync(req))
                {
                    string texto = await resp.Content.ReadAsStringAsync();
                    if (!resp.IsSuccessStatusCode)
                        throw new Exception("Receptor respondió " + (int)resp.StatusCode + ": " + texto);
                    return string.IsNullOrWhiteSpace(texto) ? null : Json.Decode(texto);
                }
            }
        }

        // Cada método regresa el id del comando en la cola
        public static async Task<int> AltaUsuarioAsync(string sn, string pin, string nombre, int privilegio)
        {
            var r = await PedirAsync(HttpMethod.Post, Base(sn) + "/usuarios", new { pin = pin, nombre = nombre, privilegio = privilegio });
            return (int)r.id;
        }

        public static async Task<int> BajaUsuarioAsync(string sn, string pin)
        {
            var r = await PedirAsync(HttpMethod.Delete, Base(sn) + "/usuarios/" + Uri.EscapeDataString(pin));
            return (int)r.id;
        }

        public static async Task<int> CapturaAsync(string sn, string pin, string tipo, int dedo)
        {
            var r = await PedirAsync(HttpMethod.Post, Base(sn) + "/usuarios/" + Uri.EscapeDataString(pin) + "/captura", new { tipo = tipo, dedo = dedo });
            return (int)r.id;
        }

        public static async Task<int> ConsultarUsuariosAsync(string sn)
        {
            var r = await PedirAsync(HttpMethod.Post, Base(sn) + "/usuarios/consultar");
            return (int)r.id;
        }

        // Espera a que el aparato responda: OK, Error, Cancelado o (si no responde) Pendiente/Enviado
        public static async Task<string> EsperarAsync(string sn, int id, int segundos)
        {
            string estado = "Pendiente";
            var limite = DateTime.Now.AddSeconds(segundos);
            while (DateTime.Now < limite)
            {
                var c = await PedirAsync(HttpMethod.Get, Base(sn) + "/comandos/" + id);
                estado = c.estado;
                if (estado == "OK" || estado == "Error" || estado == "Cancelado") return estado;
                await Task.Delay(1000);
            }
            return estado;
        }

        // Cancela si el aparato no lo ha recogido (no falla si ya se envió)
        public static async Task CancelarAsync(string sn, int id)
        {
            try { await PedirAsync(HttpMethod.Delete, Base(sn) + "/comandos/" + id); }
            catch { }
        }

        public static async Task<List<UsuarioPush>> UsuariosAsync(string sn)
        {
            var lista = new List<UsuarioPush>();
            var r = await PedirAsync(HttpMethod.Get, Base(sn) + "/usuarios");
            if (r == null) return lista;
            foreach (var u in r)
            {
                var up = new UsuarioPush
                {
                    Pin = u.pin ?? "", Nombre = u.nombre ?? "", Tarjeta = u.tarjeta ?? "",
                    Privilegio = (int)u.privilegio, Rostro = (bool)u.rostro
                };
                if (u.huellas != null)
                    foreach (var h in u.huellas) up.Huellas.Add((int)h);
                lista.Add(up);
            }
            return lista;
        }

        #endregion
    }
}
