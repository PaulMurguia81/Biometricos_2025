namespace Biometricos.ReceptorADMS.Entidades;

// Tabla reporte1 (para el Manager: clase = tabla, propiedad = columna). Sin "id" (serial): lo asigna la BD
public class Reporte1
{
    public DateTime? fecha { get; set; }
    // DATETIME HOUR TO SECOND: se graba como "HH:mm:ss"; al leer llega DateTime
    public object? hora { get; set; }
    public string? actividad { get; set; }
    public string? mensaje { get; set; }
    public int? num_inc { get; set; }
    public int? id_biometrico { get; set; }
    public int? num_transac { get; set; }
}
